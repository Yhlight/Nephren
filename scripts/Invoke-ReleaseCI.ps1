#Requires -Version 7.2
[CmdletBinding()]
param(
    [ValidateSet('All','Prepare','Safety','Restore','Build','Core','Desktop','Package','Smoke','Repeat','Update','Seal','Acceptance','Complete')][string]$Stage='All',
    [string]$RunDirectory,[string]$OutputRoot='artifacts',[switch]$VerifyOnly,[string]$BaselineCoreAssembly,
    [string]$ReviewEvidenceDirectory,[switch]$KeepIntermediates
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
$PSNativeCommandUseErrorActionPreference=$false
if(-not $IsWindows) { throw 'Release verification requires Windows.' }
Import-Module (Join-Path $PSScriptRoot 'CI.Process.psm1') -Force
$repo=Split-Path $PSScriptRoot -Parent
Push-Location $repo
$lease=$null
try {
    $artifactRoot=[IO.Path]::GetFullPath((Join-Path $repo 'artifacts'))
    $output=[IO.Path]::GetFullPath($(if([IO.Path]::IsPathFullyQualified($OutputRoot)) { $OutputRoot } else { Join-Path $repo $OutputRoot }))
    if($output -ne $artifactRoot -and -not $output.StartsWith($artifactRoot+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'OutputRoot must remain inside repository artifacts.' }
    if(-not $RunDirectory) {
        if($Stage -notin @('All','Prepare')) { throw 'A stage requires the prepared RunDirectory.' }
        $RunDirectory=Join-Path $output ('.release-'+[guid]::NewGuid().ToString('N'))
    }
    $run=[IO.Path]::GetFullPath($(if([IO.Path]::IsPathFullyQualified($RunDirectory)) { $RunDirectory } else { Join-Path $repo $RunDirectory }))
    if(-not $run.StartsWith($output+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($run) -notmatch '^(?:\.release-[a-f0-9]{32}|ci-\d+-\d+)$') { throw 'RunDirectory must be an owned .release-GUID or ci-run-attempt directory inside OutputRoot.' }
    $contextPath=Join-Path $run 'ci-state.json'
    function Source-Fingerprint {
        $paths=@(& git ls-files --cached --others --exclude-standard)|Sort-Object -Unique
        if($LASTEXITCODE -ne 0) { throw 'Cannot enumerate source.' }
        $rows=$paths|ForEach-Object { (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash+'  '+$_ }
        [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($rows -join "`n"))))
    }
    function Assert-Source {
        if((& git rev-parse HEAD).Trim() -ne $state.commit -or (-not $state.verifyOnly -and @(& git status --porcelain --untracked-files=normal).Count -ne 0) -or (Source-Fingerprint) -ne $state.fingerprint) { throw 'Source changed during verification. Evidence retained; do not publish.' }
    }
    function Save-State {
        $state.steps=@($steps.ToArray());$state.info=$info
        $temporary=$contextPath+'.tmp'
        $state|ConvertTo-Json -Depth 24|Set-Content -LiteralPath $temporary -Encoding utf8NoBOM
        [IO.File]::Move($temporary,$contextPath,$true)
    }
    if($Stage -in @('All','Prepare')) {
        if(Test-Path -LiteralPath $run) { throw 'Choose a new RunDirectory; previous evidence is never overwritten.' }
        if(@(& git status --porcelain --untracked-files=normal).Count -gt 0 -and -not $VerifyOnly) { throw 'Packaging requires clean committed source.' }
        $sdk=(& dotnet --version).Trim();$spec=Get-Content global.json -Raw|ConvertFrom-Json
        if($LASTEXITCODE -ne 0 -or $sdk -ne $spec.sdk.version) { throw "Required SDK: $($spec.sdk.version); actual: $sdk" }
        [xml]$project=Get-Content src/Nephren.Desktop/Nephren.Desktop.csproj -Raw
        $version=[string]$project.Project.PropertyGroup.Version
        if($version -notmatch '^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$') { throw 'Invalid package version.' }
        $policy=$null
        if($version -match '-rc\.') { $policy=& (Join-Path $PSScriptRoot 'Test-ReleasePolicy.ps1') -ExpectedVersion $version }
        $name="Nephren-$version-win-x64"
        if(-not $VerifyOnly) {
            foreach($suffix in @('','.zip','.zip.sha256','-validation','-acceptance','-acceptance.zip','-acceptance.zip.sha256')) {
                if(Test-Path -LiteralPath (Join-Path $output ($name+$suffix))) { throw "Refusing to overwrite $name$suffix" }
            }
        }
        New-Item -ItemType Directory -Path (Join-Path $run 'validation') -Force|Out-Null
        if($ReviewEvidenceDirectory) {
            $ReviewEvidenceDirectory=(Resolve-Path -LiteralPath $ReviewEvidenceDirectory).Path
            Copy-Item -LiteralPath $ReviewEvidenceDirectory -Destination (Join-Path $run 'validation/review-evidence') -Recurse
        }
        $branch=([string](& git branch --show-current)).Trim();if(-not $branch) { $branch='detached' }
        $state=[pscustomobject]@{schemaVersion=1;commit=(& git rev-parse HEAD).Trim();branch=$branch;fingerprint=(Source-Fingerprint);version=$version;sdk=$sdk;output=$output;run=$run;policy=$policy;verifyOnly=[bool]$VerifyOnly;keep=[bool]$KeepIntermediates;baseline=$BaselineCoreAssembly;review=$ReviewEvidenceDirectory;completed=@();steps=@();info=$null;failure=$null}
        $steps=[Collections.Generic.List[object]]::new();$info=$null;Save-State
        Write-Host "Prepared $version at $($state.commit). State: $contextPath"
        if($Stage -eq 'Prepare') { return }
    } else {
        if(-not (Test-Path -LiteralPath $contextPath -PathType Leaf)) { throw 'No prepared CI state. Run Prepare first.' }
        $state=Get-Content -LiteralPath $contextPath -Raw|ConvertFrom-Json -Depth 24
        if($state.schemaVersion -ne 1 -or $state.output -ne $output -or $state.run -ne $run) { throw 'CI context does not match this run.' }
        $steps=[Collections.Generic.List[object]]::new();foreach($step in $state.steps) { $steps.Add($step) };$info=$state.info
    }
    $lease=[IO.FileStream]::new((Join-Path $run 'ci.lock'),[IO.FileMode]::OpenOrCreate,[IO.FileAccess]::ReadWrite,[IO.FileShare]::None)
    $logs=Join-Path $run 'validation';$version=$state.version;$commit=$state.commit;$policy=$state.policy
    $name="Nephren-$version-win-x64";$app=Join-Path $run $name;$candidate=Join-Path $run 'candidate.zip';$unpacked=Join-Path $run 'unpacked'
    $final=Join-Path $output $name;$finalZip=$final+'.zip';$kit=Join-Path $run ($name+'-acceptance')
    $pwsh=(Get-Process -Id $PID).Path
    $properties=@('-p:ContinuousIntegrationBuild=true',"-p:SourceRevisionId=$commit","-p:InformationalVersion=$version+$commit",'-p:IncludeSourceRevisionInInformationalVersion=false')
    function Process-Step([string]$Name,[string]$Executable,[string[]]$Arguments,[int]$Seconds=600,[int]$MinimumCases=0) {
        Write-Host "[$Name] $Executable $($Arguments -join ' ')"
        $result=Invoke-CIProcess -FilePath $Executable -Arguments $Arguments -LogPath (Join-Path $logs ($Name+'.log')) -TimeoutSeconds $Seconds
        $steps.Add([pscustomobject]@{name=$Name;exitCode=$result.exitCode;passedCases=$result.passedCases;elapsedMs=$result.elapsedMs;log=$Name+'.log'})
        Save-State
        if($result.exitCode -ne 0 -or $result.passedCases -lt $MinimumCases) { throw "$Name failed or reported fewer than $MinimumCases passing cases. Logs: $logs" }
    }
    function Write-Metadata {
        $info.validation.steps=@($steps.ToArray())
        $info|ConvertTo-Json -Depth 24|Set-Content -LiteralPath (Join-Path $app 'build-info.json') -Encoding utf8NoBOM
        $hashes=foreach($file in Get-ChildItem -LiteralPath $app -Recurse -File|Sort-Object FullName) {
            if($file.FullName -eq (Join-Path $app 'SHA256SUMS.txt')) { continue }
            '{0}  {1}' -f (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash,[IO.Path]::GetRelativePath($app,$file.FullName).Replace('\','/')
        }
        $hashes|Set-Content -LiteralPath (Join-Path $app 'SHA256SUMS.txt') -Encoding utf8NoBOM
    }
    $order=@('Safety','Restore','Build','Core','Desktop','Package','Smoke','Repeat','Update','Seal','Acceptance','Complete')
    $phases=if($Stage -eq 'All') { if($state.verifyOnly) { $order[0..4] } else { $order } } else { @($Stage) }
    foreach($phase in $phases) {
        $position=[array]::IndexOf($order,$phase)
        if($state.completed.Count -ne $position) { throw "Stage $phase requires all previous stages exactly once. Completed: $($state.completed -join ', ')" }
        Assert-Source
        Write-Host "::group::Release CI / $phase"
        try {
            switch($phase) {
                Safety { Process-Step '00-ci-tests' $pwsh @('-NoProfile','-File',(Join-Path $PSScriptRoot 'Test-CIPipeline.ps1')) 90 3;Process-Step '00-cleanup' $pwsh @('-NoProfile','-File',(Join-Path $PSScriptRoot 'Test-ArtifactCleanup.ps1')) 120 2 }
                Restore {
                    if($null -ne $policy -and -not $state.verifyOnly) { Process-Step '00-baseline' $pwsh @('-NoProfile','-File',(Join-Path $PSScriptRoot 'Get-ReleaseBaseline.ps1')) 240 1 }
                    Process-Step '01-restore' 'dotnet' @('restore','Nephren.slnx','--locked-mode') 240
                    Process-Step '05-release-restore' 'dotnet' @('restore','src/Nephren.Desktop','-r','win-x64','-p:SelfContained=true','--locked-mode') 240
                }
                Build { Process-Step '02-build' 'dotnet' (@('build','Nephren.slnx','-c','Release','--no-restore','--no-incremental','-warnaserror')+$properties) 360 }
                Core {
                    $arguments=@('run','--project','tests/Nephren.Regression','-c','Release','--no-build','--no-restore')
                    $baseline=$state.baseline
                    if(-not $baseline -and $null -ne $policy -and -not $state.verifyOnly) { $baseline=Join-Path $repo ("artifacts/release-baselines/$($policy.previousVersion.version)-$($policy.previousVersion.zipSha256.Substring(0,12))/Nephren-$($policy.previousVersion.version)-win-x64/Nephren.Core.dll") }
                    if($baseline) { $arguments+=@('--','--baseline',$baseline) }
                    Process-Step '03-core' 'dotnet' $arguments 480 132
                }
                Desktop { Process-Step '04-desktop' 'dotnet' @('run','--project','tests/Nephren.Desktop.Regression','-c','Release','--no-build','--no-restore') 600 196 }
                Package {
                    Process-Step '06-publish' 'dotnet' (@('publish','src/Nephren.Desktop','-c','Release','-r','win-x64','--self-contained','true','--no-restore','-warnaserror','-p:DebugType=None','-p:CopyOutputSymbolsToPublishDirectory=false','-o',$app)+$properties) 360
                    foreach($relative in @('Nephren.exe','Nephren.dll','Nephren.Core.dll','coreclr.dll','hostfxr.dll','PresentationFramework.dll','README.md','LICENSE','CHANGELOG.md','THIRD-PARTY-NOTICES.md','samples/IndustryDemo.lordjson','samples/IndustryDemo.aivjson','licenses/Microsoft.NETCore.App/LICENSE.txt','licenses/Microsoft.WindowsDesktop.App/LICENSE.txt')) { if(-not (Test-Path -LiteralPath (Join-Path $app $relative) -PathType Leaf)) { throw "Package file missing: $relative" } }
                    $frameworks=@((Get-Content (Join-Path $app 'Nephren.runtimeconfig.json') -Raw|ConvertFrom-Json).runtimeOptions.includedFrameworks)
                    if(@($frameworks|Where-Object name -eq 'Microsoft.NETCore.App').Count -ne 1 -or @($frameworks|Where-Object name -eq 'Microsoft.WindowsDesktop.App').Count -ne 1) { throw 'Package is not self-contained.' }
                    $info=[pscustomobject]@{schemaVersion=1;version=$version;source=[pscustomobject]@{commit=$commit;branch=$state.branch;dirty=$false;fingerprint=$state.fingerprint};distribution=[pscustomobject]@{repository='https://github.com/Yhlight/Nephren';license='MIT';channel='GitHub prerelease';automaticUpdates=$true;updateProtocol=1;configurationFormat=1;workspaceFormat=3;blueprintCompanionFormat=2;executableSignature=[string](Get-AuthenticodeSignature (Join-Path $app 'Nephren.exe')).Status;assemblySignature=[string](Get-AuthenticodeSignature (Join-Path $app 'Nephren.dll')).Status};build=[pscustomobject]@{createdUtc=[datetime]::UtcNow.ToString('o');sdk=$state.sdk;configuration='Release';runtimeIdentifier='win-x64';selfContained=$true;frameworks=$frameworks};compatibilityBaseline=[pscustomobject]@{gameVersion='V2.8.2';gameSteamBuild='24816905';editorVersion='V1.11';editorSteamBuild='24595650';revalidatedByThisRelease=$false};releasePolicy=$policy;validation=[pscustomobject]@{steps=@();packageContents='passed';packageStartup='pending';hashes='SHA256SUMS.txt';environmentAcceptance=[pscustomobject]@{artifact=$name+'-acceptance.zip';standaloneRunner=$true;independentEnvironmentRevalidated=$false};notes=@(Get-Content (Join-Path $logs '04-desktop.log')|Where-Object { $_.StartsWith('INFO ') })}}
                    $info.validation|Add-Member -NotePropertyName performance -NotePropertyValue @(Get-Content (Join-Path $logs '03-core.log')|Where-Object { $_.StartsWith('PERF ') }|ForEach-Object { $_.Substring(5)|ConvertFrom-Json })
                    $coreMetrics=@(Get-Content (Join-Path $logs '03-core.log')|Where-Object { $_.StartsWith('INFO {') }|ForEach-Object { $_.Substring(5)|ConvertFrom-Json })
                    $info.validation|Add-Member -NotePropertyName storage -NotePropertyValue @($coreMetrics|Where-Object { $_.PSObject.Properties.Name -contains 'storage' })
                    $info.validation|Add-Member -NotePropertyName blueprint -NotePropertyValue @($coreMetrics|Where-Object { $_.PSObject.Properties.Name -contains 'blueprintPaste' }|ForEach-Object { $_.blueprintPaste })
                    Write-Metadata
                }
                Smoke {
                    [IO.Compression.ZipFile]::CreateFromDirectory($app,$candidate,[IO.Compression.CompressionLevel]::Optimal,$false)
                    [IO.Compression.ZipFile]::ExtractToDirectory($candidate,$unpacked)
                    Process-Step '07-package-smoke' 'dotnet' @('run','--project','tests/Nephren.Desktop.Regression','-c','Release','--no-build','--no-restore','--','--package',$unpacked,$commit,$version,'--evidence',(Join-Path $logs 'package-smoke')) 360 14
                }
                Repeat { Process-Step '08-library-repeat' 'dotnet' @('run','--project','tests/Nephren.Desktop.Regression','-c','Release','--no-build','--no-restore','--','--package',$unpacked,$commit,$version,'--scenario','library','--repeat','20','--evidence',(Join-Path $logs 'package-smoke')) 300 20 }
                Update {
                    $arguments=@('-NoProfile','-File',(Join-Path $PSScriptRoot 'Test-SelfUpdate.ps1'),'-PackageDirectory',$unpacked,'-EvidenceDirectory',(Join-Path $logs 'self-update'))
                    if($null -ne $policy) { $arguments+=@('-BaselineDirectory',(Join-Path $repo ("artifacts/release-baselines/$($policy.previousVersion.version)-$($policy.previousVersion.zipSha256.Substring(0,12))/Nephren-$($policy.previousVersion.version)-win-x64"))) }
                    if($state.keep) { $arguments+='-KeepFixture' }
                    Process-Step '09-self-update' $pwsh $arguments 300 1
                }
                Seal {
                    $info.validation.packageStartup='passed: actual ZIP extraction, mixed workspaces, recovery, readonly and 20 library interactions'
                    Write-Metadata
                    $sealed=Join-Path $run ($name+'.zip');[IO.Compression.ZipFile]::CreateFromDirectory($app,$sealed,[IO.Compression.CompressionLevel]::Optimal,$false)
                    $verified=Join-Path $run 'verified';[IO.Compression.ZipFile]::ExtractToDirectory($sealed,$verified)
                    & (Join-Path $PSScriptRoot 'Test-ReleasePackage.ps1') -PackageDirectory $verified -ExpectedCommit $commit -ExpectedVersion $version
                    Assert-Source
                    $hash=(Get-FileHash $sealed -Algorithm SHA256).Hash
                    [IO.File]::WriteAllText($sealed+'.sha256',"$hash  $name.zip`n")
                    [IO.Directory]::Move($app,$final);[IO.File]::Move($sealed,$finalZip);[IO.File]::Move($sealed+'.sha256',$finalZip+'.sha256')
                }
                Acceptance {
                    $arguments=@('-NoProfile','-File',(Join-Path $PSScriptRoot 'New-AcceptanceKit.ps1'),'-PackageDirectory',$final,'-OutputDirectory',$kit)
                    if($null -ne $policy) { $arguments+=@('-BaselineDirectory',(Join-Path $repo ("artifacts/release-baselines/$($policy.previousVersion.version)-$($policy.previousVersion.zipSha256.Substring(0,12))/Nephren-$($policy.previousVersion.version)-win-x64"))) }
                    if($state.review) { $arguments+=@('-ReviewEvidenceDirectory',$state.review) }
                    Process-Step '10-acceptance' $pwsh $arguments 360 6
                    [IO.Directory]::Move($kit,$final+'-acceptance');[IO.File]::Move($kit+'.zip',$final+'-acceptance.zip');[IO.File]::Move($kit+'.zip.sha256',$final+'-acceptance.zip.sha256')
                }
                Complete { Assert-Source }
            }
            $state.completed+=@($phase);$state.failure=$null;Save-State
        } catch { $state.failure=[pscustomobject]@{stage=$phase;message=$_.Exception.Message;utc=[datetime]::UtcNow.ToString('o')};Save-State;throw }
        finally { Write-Host '::endgroup::' }
    }
    if($state.completed -contains 'Complete') {
        Copy-Item -LiteralPath $contextPath -Destination (Join-Path $logs 'ci-state.json')
        [IO.Directory]::Move($logs,$final+'-validation')
        $lease.Dispose();$lease=$null
        if(-not $state.keep) { Remove-Item -LiteralPath $run -Recurse -Force -ErrorAction Stop }
        Write-Host "Release: $finalZip"
    } elseif($state.verifyOnly -and $Stage -eq 'All') { Write-Host "Verification passed; no package created. Evidence: $logs" }
} finally { if($lease) { $lease.Dispose() };Pop-Location }
