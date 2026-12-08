#Requires -Version 7.2
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('nephren-cleanup-test-' + [guid]::NewGuid().ToString('N'))
$root = Join-Path $fixture 'artifacts'
$script = Join-Path $PSScriptRoot 'Clean-Artifacts.ps1'
function Assert([bool]$Value, [string]$Message) { if (-not $Value) { throw $Message } }
function Put([string]$Relative, [string]$Value = 'fixture') {
    $path = Join-Path $root $Relative
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($path)) | Out-Null
    [IO.File]::WriteAllText($path, $Value)
    return $path
}
function Archive([string]$Name) {
    $path = Join-Path $root $Name; $zip = "$path.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($path, $zip)
    [IO.File]::WriteAllText("$zip.sha256", (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash + '  ' + [IO.Path]::GetFileName($zip))
}
try {
    [IO.Directory]::CreateDirectory($root) | Out-Null
    $staging = '.release-' + ('a' * 32)
    $payload = Put "$staging/unpacked/app.bin"
    $evidence = Put "$staging/validation/result.log"
    $acceptance = "$staging/Nephren-0.0.7-win-x64-acceptance"
    $acceptanceApp = Put "$acceptance/application/app.bin"
    $acceptanceRunner = Put "$acceptance/runner/runner.bin"
    $acceptanceEvidence = Put "$acceptance/validation/failed.log"
    $old = 'Nephren-0.0.1-win-x64'; $oldFile = Put "$old/app.bin"; Archive $old
    $modified = 'Nephren-0.0.2-win-x64'; $modifiedFile = Put "$modified/app.bin"; Archive $modified
    [IO.File]::WriteAllText($modifiedFile, 'modified')
    $extra = 'Nephren-0.0.3-win-x64'; $null = Put "$extra/app.bin"; Archive $extra; $private = Put "$extra/my-work.txt" 'keep'
    $broken = 'Nephren-0.0.4-win-x64'; $brokenFile = Put "$broken/app.bin"; Archive $broken
    [IO.File]::AppendAllText((Join-Path $root "$broken.zip"), 'broken')
    $newest = 'Nephren-9.0.0-preview.10-win-x64'; $latestFile = Put "$newest/app.bin"; Archive $newest
    $pinned = 'Nephren-0.0.5-win-x64'; $pinnedFile = Put "$pinned/app.bin"; Archive $pinned
    $same = 'Nephren-0.0.6-win-x64'; $sameFile = Put "$same/app.bin"; Archive $same
    [IO.File]::WriteAllText($sameFile, 'changed')
    $unknown = Put 'research/private-input.aivjson'
    $oldTime = [datetime]::UtcNow.AddDays(-7)
    Get-ChildItem -LiteralPath $root -Recurse -Force | Sort-Object { $_.FullName.Length } -Descending | ForEach-Object { $_.LastWriteTimeUtc = $oldTime }
    $recent = Put ('.release-' + ('b' * 32) + '/unpacked/new.bin')
    $plan = & $script -ArtifactsDirectory $root -KeepVersion '0.0.5' -KeepLatest 1 -PassThru
    Assert (Test-Path -LiteralPath $payload) 'Preview deleted staging.'
    Assert (@($plan.Entries | Where-Object Status -eq 'candidate').Count -eq 5) 'Preview selected unexpected targets.'
    Assert (@($plan.Entries | Where-Object Status -eq 'protected').Count -eq 4) 'Modified, extra, corrupt or recent content was not protected.'
    $null = & $script -ArtifactsDirectory $root -KeepVersion '0.0.5' -KeepLatest 1 -Apply -WhatIf -PassThru
    Assert (Test-Path -LiteralPath $payload) 'WhatIf deleted staging.'
    $result = & $script -ArtifactsDirectory $root -KeepVersion '0.0.5' -KeepLatest 1 -Apply -PassThru
    Assert (-not (Test-Path -LiteralPath $payload) -and -not (Test-Path -LiteralPath $oldFile)) 'Apply did not remove verified candidates.'
    Assert (-not (Test-Path -LiteralPath $acceptanceApp) -and -not (Test-Path -LiteralPath $acceptanceRunner) -and (Test-Path -LiteralPath $acceptanceEvidence)) 'Acceptance cleanup removed nested validation evidence.'
    foreach ($path in @($evidence, $modifiedFile, $private, $brokenFile, $latestFile, $pinnedFile, $sameFile, $unknown, $recent, (Join-Path $root "$old.zip"))) { Assert (Test-Path -LiteralPath $path) "Protected file was deleted: $path" }
    Assert ([IO.File]::ReadAllText($sameFile) -eq 'changed') 'Per-file verification missed a same-size modification.'
    Assert ($result.DeletedBytes -gt 0) 'Deletion report did not record freed bytes.'
    $rejected = $false
    try { $null = & $script -ArtifactsDirectory $fixture } catch { $rejected = $true }
    Assert $rejected 'A non-artifacts root was accepted.'
    $outside = Join-Path $fixture 'outside'; [IO.Directory]::CreateDirectory($outside) | Out-Null
    $outsideFile = Join-Path $outside 'keep.txt'; [IO.File]::WriteAllText($outsideFile, 'keep')
    $junction = Join-Path $root ('.release-' + ('c' * 32))
    New-Item -ItemType Junction -Path $junction -Value $outside | Out-Null
    try { $null = & $script -ArtifactsDirectory $root -Apply -MinimumAgeHours 0 } catch { }
    Assert ([IO.File]::ReadAllText($outsideFile) -eq 'keep') 'Cleanup followed a junction outside artifacts.'
    Remove-Item -LiteralPath $junction -Force
    $failedRoots=@()
    foreach($number in 1..4) {
        $failedRoot="local/Nephren-0.0.9-local-20260101-00000$number"
        $failedRoots+=$failedRoot
        $null=Put "$failedRoot/validation/source-files.sha256" (('A'*64)+'  src/example.cs')
        $null=Put "$failedRoot/build/output.bin"
        $null=Put "$failedRoot/validation/unpacked/Nephren.exe"
        $null=Put "$failedRoot/validation/candidate.zip"
        $null=Put "$failedRoot/validation/startup/failed.log"
        $null=Put "$failedRoot/app/Nephren.exe"
        $null=Put "$failedRoot/fixture/user-input.txt"
    }
    $unknownFailed='local/Nephren-0.0.9-local-20250101-000000'
    $null=Put "$unknownFailed/build/output.bin"
    Get-ChildItem -LiteralPath (Join-Path $root 'local') -Recurse -Force | Sort-Object { $_.FullName.Length } -Descending | ForEach-Object { $_.LastWriteTimeUtc=$oldTime }
    $default=& $script -ArtifactsDirectory $root -PassThru
    Assert (@($default.Entries | Where-Object { $_.Path.Contains('Older failed') -or $_.Reason.StartsWith('Older failed') }).Count -eq 0) 'Default cleanup selected failed runs.'
    $failedPlan=& $script -ArtifactsDirectory $root -IncludeFailedLocalBuilds -PassThru
    Assert (@($failedPlan.Entries | Where-Object { $_.Reason.StartsWith('Older failed') }).Count -eq 6) 'Failed retention did not keep the newest two runs.'
    $null=& $script -ArtifactsDirectory $root -IncludeFailedLocalBuilds -Apply -PassThru
    foreach($failedRoot in $failedRoots) {
        foreach($evidencePath in @('validation/source-files.sha256','validation/startup/failed.log','app/Nephren.exe','fixture/user-input.txt')) { Assert (Test-Path -LiteralPath (Join-Path $root "$failedRoot/$evidencePath")) 'Failed cleanup removed evidence or an unsealed app.' }
    }
    Assert (-not (Test-Path -LiteralPath (Join-Path $root "$($failedRoots[0])/build"))) 'Old failed compiler output retained unexpectedly.'
    Assert (Test-Path -LiteralPath (Join-Path $root "$($failedRoots[3])/build")) 'Newest failed compiler output was deleted.'
    Assert (Test-Path -LiteralPath (Join-Path $root "$unknownFailed/build/output.bin")) 'Unknown failed directory was selected.'
    Write-Output 'PASS Artifact cleanup preview, WhatIf, verified archives, edits, extras, checksums, retention, age and path boundaries'
    Write-Output 'PASS Failed local cleanup requires opt-in and source evidence and preserves newest failures apps fixtures and logs'
} finally {
    $full = [IO.Path]::GetFullPath($fixture)
    $tempPrefix = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath([IO.Path]::GetTempPath())) + [IO.Path]::DirectorySeparatorChar
    if ($full.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($full).StartsWith('nephren-cleanup-test-')) { Remove-Item -LiteralPath $full -Recurse -Force }
}
