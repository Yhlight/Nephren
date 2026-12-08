#Requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackageDirectory,[Parameter(Mandatory)][string]$EvidenceDirectory,[string]$BaselineDirectory,[switch]$KeepFixture)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$package=(Resolve-Path -LiteralPath $PackageDirectory).Path
$evidence=[IO.Path]::GetFullPath($EvidenceDirectory)
[IO.Directory]::CreateDirectory($evidence) | Out-Null
$fixture=Join-Path $evidence ('fixture-'+[guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($fixture) | Out-Null
$install=Join-Path $fixture '程序 安装目录'
$staging=Join-Path $fixture '更新 暂存目录'
$source=if($BaselineDirectory -and (Test-Path -LiteralPath (Join-Path $BaselineDirectory 'Nephren.exe'))) { (Resolve-Path -LiteralPath $BaselineDirectory).Path } else { $package }
Copy-Item -LiteralPath $source -Destination $install -Recurse
Copy-Item -LiteralPath $package -Destination $staging -Recurse
$settings=Join-Path $fixture 'settings.json'
$data=Join-Path $fixture '作品 数据'
@{ DataDirectory=$data;WorkOffline=$true;CheckForUpdates=$false } | ConvertTo-Json | Set-Content -LiteralPath $settings -Encoding utf8NoBOM
$note=Join-Path $install '用户备注.txt'
[IO.File]::WriteAllText($note,'Preserve this extra file during update')
$fragmentDirectory = Join-Path $fixture 'blueprint-fragments'
[IO.Directory]::CreateDirectory($fragmentDirectory) | Out-Null
$fragmentFile = Join-Path $fragmentDirectory 'a565d9c835fb4da7b1e73b9821e964fa.nephren-fragment'
[IO.File]::WriteAllText($fragmentFile, '{"version":1,"name":"保留片段","fragment":{"version":1,"source":"fixture","pauseDelay":100,"frames":[{"itemType":25,"tilePositionOfsets":[5050],"shouldPause":false}],"miscItems":[]}}')
$fragmentHash = (Get-FileHash -LiteralPath $fragmentFile -Algorithm SHA256).Hash
$info=Get-Content -LiteralPath (Join-Path $package 'build-info.json') -Raw | ConvertFrom-Json
$main=$null; $helper=$null; $restarted=$null; $completed=$false
try {
    $start=[Diagnostics.ProcessStartInfo]::new((Join-Path $install 'Nephren.exe'))
    $start.WorkingDirectory=$install; $start.UseShellExecute=$false; $start.WindowStyle=[Diagnostics.ProcessWindowStyle]::Hidden
    $start.ArgumentList.Add('--settings'); $start.ArgumentList.Add($settings)
    $main=[Diagnostics.Process]::Start($start)
    $watch=[Diagnostics.Stopwatch]::StartNew()
    do {
        Start-Sleep -Milliseconds 150; $main.Refresh()
        if($main.HasExited) { throw 'Update fixture exited before readiness.' }
        if($watch.Elapsed.TotalSeconds -gt 30) { throw 'Update fixture did not become ready.' }
    } until($main.MainWindowHandle -ne 0)
    $rc3InstallName=[IO.Path]::GetFileName($install)
    $updateId=[guid]::NewGuid().ToString('N')
    $plan=[pscustomobject]@{ InstallDirectory=$install;StagingDirectory=$staging;Version=[string]$info.version;InstalledManifestHash=(Get-FileHash -LiteralPath (Join-Path $install 'SHA256SUMS.txt') -Algorithm SHA256).Hash;PreparedDirectory=(Join-Path $fixture ($rc3InstallName+'.update-'+$updateId));BackupDirectory=(Join-Path $fixture ($rc3InstallName+'.previous-'+$updateId));ParentProcessId=$main.Id;ParentStartUtcTicks=$main.StartTime.ToUniversalTime().Ticks;SettingsPath=$settings }
    $planPath=Join-Path $fixture 'install-plan.json'
    $plan | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $planPath -Encoding utf8NoBOM
    $helperStart=[Diagnostics.ProcessStartInfo]::new((Join-Path $staging 'Nephren.exe'))
    $helperStart.WorkingDirectory=$staging; $helperStart.UseShellExecute=$false; $helperStart.WindowStyle=[Diagnostics.ProcessWindowStyle]::Hidden
    $helperStart.ArgumentList.Add('--apply-update'); $helperStart.ArgumentList.Add($planPath)
    $helper=[Diagnostics.Process]::Start($helperStart)
    if(-not $main.CloseMainWindow()) { throw 'Cannot close the original update fixture.' }
    if(-not $main.WaitForExit(20000)) { throw 'Original update fixture did not exit.' }
    $watch.Restart()
    while(-not $helper.WaitForExit(1000)) {
        if($watch.Elapsed.TotalSeconds -gt 180) { throw ('Update helper failed or timed out. Progress: '+$planPath+'.progress.log') }
    }
    if($helper.ExitCode -ne 0) { throw 'Update helper failed.' }
    $result=Get-Content -LiteralPath ($planPath+'.result.json') -Raw | ConvertFrom-Json
    if(-not $result.success) { throw 'Update helper reported failure.' }
    foreach($line in [IO.File]::ReadAllLines((Join-Path $install 'SHA256SUMS.txt'))) {
        $relative=$line.Substring(66)
        $target=[IO.Path]::GetFullPath((Join-Path $install $relative))
        if(-not $target.StartsWith($install+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or (Get-FileHash -LiteralPath $target -Algorithm SHA256).Hash -ne $line.Substring(0,64)) { throw 'Installed file verification failed.' }
    }
    if([IO.File]::ReadAllText($note) -ne 'Preserve this extra file during update' -or -not [IO.Directory]::Exists($plan.BackupDirectory)) { throw 'Update lost the previous program or an extra file.' }
    if((Get-FileHash -LiteralPath $fragmentFile -Algorithm SHA256).Hash -ne $fragmentHash) { throw 'Update changed the saved blueprint fragment library.' }
    $watch.Restart()
    do {
        $restarted=Get-Process -Name Nephren -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq (Join-Path $install 'Nephren.exe') } | Select-Object -First 1
        if($null -ne $restarted) { $restarted.Refresh() }
        if($watch.Elapsed.TotalSeconds -gt 30) { throw 'Updated application did not restart.' }
        Start-Sleep -Milliseconds 150
    } until($null -ne $restarted -and $restarted.MainWindowHandle -ne 0)
    $null=$restarted.Handle
    $watch.Restart()
    do {
        if(-not $restarted.HasExited) { $restarted.CloseMainWindow() | Out-Null }
        if($watch.Elapsed.TotalSeconds -gt 25) { throw 'Updated application did not accept closing after startup.' }
    } until($restarted.WaitForExit(250))
    if($restarted.ExitCode -ne 0) { throw ('Updated application exit code: '+$restarted.ExitCode) }
    $state=Get-Content -LiteralPath $settings -Raw | ConvertFrom-Json
    if($state.Values.DataDirectory -ne $data) { throw 'Update changed the work directory.' }
    @{ passed=$true;sourceVersion=(Get-Content -LiteralPath (Join-Path $plan.BackupDirectory 'build-info.json') -Raw | ConvertFrom-Json).version;targetVersion=$info.version;sourceCommit=$info.source.commit;fixture=$fixture;fixtureRetained=[bool]$KeepFixture;preservedExtraFile=$true;restarted=$true } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $evidence 'self-update-result.json') -Encoding utf8NoBOM
    $completed=$true
    Write-Host 'PASS Packaged self-update waits for exit, preserves files and restarts the new program'
} finally {
    foreach($process in @($main,$helper,$restarted)) {
        if($null -eq $process) { continue }
        try { if(-not $process.HasExited) { $process.Kill(); $process.WaitForExit() } } catch [InvalidOperationException] { }
        $process.Dispose()
    }
    if ($completed -and -not $KeepFixture) {
        $full = [IO.Path]::GetFullPath($fixture)
        if (-not $full.StartsWith([IO.Path]::GetFullPath($evidence) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($full) -notmatch '^fixture-[a-f0-9]{32}$') { throw 'Self-update cleanup escaped its owned fixture.' }
        Remove-Item -LiteralPath $full -Recurse -Force
    }
}
