#Requires -Version 7.2
[CmdletBinding()]
param([switch]$VerifyOnly, [string]$BaselineCoreAssembly, [string]$ReviewEvidenceDirectory, [switch]$KeepIntermediates)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (-not $IsWindows) { throw 'Nephren release verification requires Windows.' }

$repoRoot = Split-Path $PSScriptRoot -Parent
Push-Location $repoRoot
try {
    $commit = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'A Git source commit is required.' }
    $branch = ([string](& git branch --show-current)).Trim()
    if ($branch.Length -eq 0) { $branch = 'detached' }
    $sourceState = @(& git status --porcelain --untracked-files=normal)
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect Git source state.' }
    if (-not $VerifyOnly -and $sourceState.Count -ne 0) {
        throw 'Release packaging requires a clean Git working tree. Use -VerifyOnly to validate pending changes.'
    }
    $sdkSpec = Get-Content global.json -Raw | ConvertFrom-Json
    $sdk = (& dotnet --version).Trim()
    if ($LASTEXITCODE -ne 0 -or $sdk -ne $sdkSpec.sdk.version) { throw "Required SDK: $($sdkSpec.sdk.version); actual: $sdk" }
    [xml]$project = Get-Content src/Nephren.Desktop/Nephren.Desktop.csproj -Raw
    $version = [string]$project.Project.PropertyGroup.Version
    if ($version -notmatch '^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$') { throw "Invalid package version: $version" }
    $releasePolicy = $null
    $baselineVersion = '0.3.0-preview.11'
    $baselineDirectory = Join-Path $repoRoot "artifacts/Nephren-$baselineVersion-win-x64"
    if ($version -match '-rc\.') {
        $releasePolicy = & (Join-Path $PSScriptRoot 'Test-ReleasePolicy.ps1') -ExpectedVersion $version
        $baselineVersion = $releasePolicy.previousVersion.version
        if(-not $VerifyOnly) {
            $verifiedBaseline = & (Join-Path $PSScriptRoot 'Get-ReleaseBaseline.ps1')
            $baselineDirectory=$verifiedBaseline.Directory
            if(-not $BaselineCoreAssembly) { $BaselineCoreAssembly=Join-Path $baselineDirectory 'Nephren.Core.dll' }
        }
    }
    $packageName = "Nephren-$version-win-x64"
    $outputRoot = Join-Path $repoRoot 'artifacts'
    $finalDirectory = Join-Path $outputRoot $packageName
    $finalZip = "$finalDirectory.zip"
    if (-not $VerifyOnly) {
        foreach ($path in @($finalDirectory, $finalZip, "$finalZip.sha256", "$finalDirectory-validation", "$finalDirectory-acceptance", "$finalDirectory-acceptance.zip", "$finalDirectory-acceptance.zip.sha256")) {
            if (Test-Path -LiteralPath $path) { throw "Refusing to overwrite an existing release: $path" }
        }
    }
    $runRoot = Join-Path $outputRoot ('.release-' + [guid]::NewGuid().ToString('N'))
    $logs = Join-Path $runRoot 'validation'
    New-Item -ItemType Directory -Path $logs -Force | Out-Null
    if ($ReviewEvidenceDirectory) {
        $ReviewEvidenceDirectory = (Resolve-Path -LiteralPath $ReviewEvidenceDirectory).Path
        if (-not (Test-Path -LiteralPath $ReviewEvidenceDirectory -PathType Container)) { throw 'Review evidence must be a directory.' }
        Copy-Item -LiteralPath $ReviewEvidenceDirectory -Destination (Join-Path $logs 'review-evidence') -Recurse
    }
    $steps = [System.Collections.Generic.List[object]]::new()
    $lockPaths = @(
        'src/Nephren.Core/packages.lock.json', 'src/Nephren.Desktop/packages.lock.json',
        'tests/Nephren.Regression/packages.lock.json', 'tests/Nephren.Desktop.Regression/packages.lock.json'
    )
    $lockHashes = @{}
    foreach ($path in $lockPaths) { $lockHashes[$path] = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }

    function Assert-LocksUnchanged {
        foreach ($path in $lockPaths) {
            if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $lockHashes[$path]) {
                throw "Dependency lock changed during verification: $path"
            }
        }
    }

    function Invoke-DotnetStep([string]$Name, [string[]]$Arguments, [switch]$RequireCases) {
        Write-Host "`n[$Name] dotnet $($Arguments -join ' ')"
        $lines = [System.Collections.Generic.List[string]]::new()
        & dotnet @Arguments 2>&1 | ForEach-Object { $line = $_.ToString(); $lines.Add($line); Write-Host $line }
        $exitCode = $LASTEXITCODE
        [IO.File]::WriteAllLines((Join-Path $logs "$Name.log"), $lines)
        $passed = @($lines | Where-Object { $_ -match '^PASS ' }).Count
        $steps.Add([ordered]@{ name = $Name; exitCode = $exitCode; passedCases = $passed; log = "$Name.log" })
        if ($exitCode -ne 0) { throw "$Name failed ($exitCode). Logs retained at $logs" }
        if ($RequireCases -and $passed -eq 0) { throw "$Name reported no passing cases. Logs retained at $logs" }
    }

    $buildProperties = @('-p:ContinuousIntegrationBuild=true', "-p:SourceRevisionId=$commit",
        "-p:InformationalVersion=$version+$commit", '-p:IncludeSourceRevisionInInformationalVersion=false')
    Invoke-DotnetStep '01-restore' @('restore', 'Nephren.slnx', '--locked-mode')
    Assert-LocksUnchanged
    Invoke-DotnetStep '02-build' (@('build', 'Nephren.slnx', '-c', 'Release', '--no-restore', '--no-incremental', '-warnaserror') + $buildProperties)
    $coreArguments = @('run', '--project', 'tests/Nephren.Regression', '-c', 'Release', '--no-build', '--no-restore')
    if ($BaselineCoreAssembly) { $coreArguments += @('--', '--baseline', (Resolve-Path -LiteralPath $BaselineCoreAssembly).Path) }
    Invoke-DotnetStep '03-core' $coreArguments -RequireCases
    Invoke-DotnetStep '04-desktop' @('run', '--project', 'tests/Nephren.Desktop.Regression', '-c', 'Release', '--no-build', '--no-restore') -RequireCases
    Invoke-DotnetStep '05-release-restore' @('restore', 'src/Nephren.Desktop', '-r', 'win-x64', '-p:SelfContained=true', '--locked-mode')
    Assert-LocksUnchanged

    if ($VerifyOnly) {
        Write-Host "`nVerification passed. No release package created. Logs: $logs"
        return
    }

    $stagedDirectory = Join-Path $runRoot $packageName
    $stagedZip = "$stagedDirectory.zip"
    Invoke-DotnetStep '06-publish' (@('publish', 'src/Nephren.Desktop', '-c', 'Release', '-r', 'win-x64', '--self-contained', 'true',
        '--no-restore', '-warnaserror', '-p:DebugType=None', '-p:CopyOutputSymbolsToPublishDirectory=false', '-o', $stagedDirectory) + $buildProperties)
    Assert-LocksUnchanged
    foreach ($relative in @('Nephren.exe', 'Nephren.dll', 'Nephren.Core.dll', 'coreclr.dll', 'hostfxr.dll', 'PresentationFramework.dll',
            'README.md', 'LICENSE', 'CHANGELOG.md', 'THIRD-PARTY-NOTICES.md', 'docs/release-validation.md', 'docs/release-baseline.md',
            'docs/updating-and-recovery.md', 'docs/public-release-checklist.md',
            'samples/IndustryDemo.lordjson', 'samples/IndustryDemo.aivjson',
            'licenses/Microsoft.NETCore.App/LICENSE.txt', 'licenses/Microsoft.NETCore.App/THIRD-PARTY-NOTICES.txt',
            'licenses/Microsoft.WindowsDesktop.App/LICENSE.txt')) {
        if (-not (Test-Path -LiteralPath (Join-Path $stagedDirectory $relative) -PathType Leaf)) { throw "Package file missing: $relative" }
    }
    $runtime = Get-Content (Join-Path $stagedDirectory 'Nephren.runtimeconfig.json') -Raw | ConvertFrom-Json
    $frameworks = @($runtime.runtimeOptions.includedFrameworks)
    if (@($frameworks | Where-Object { $_.name -eq 'Microsoft.NETCore.App' }).Count -ne 1 -or
        @($frameworks | Where-Object { $_.name -eq 'Microsoft.WindowsDesktop.App' }).Count -ne 1) { throw 'Package is not self-contained.' }

    $info = [ordered]@{
        schemaVersion = 1
        version = $version
        source = [ordered]@{ commit = $commit; branch = $branch; dirty = $false }
        distribution = [ordered]@{ repository = 'https://github.com/Yhlight/Nephren'; license = 'MIT'; channel = 'GitHub prerelease'; automaticUpdates = $true; updateProtocol = 1
            configurationFormat = 1; workspaceFormat = 3; blueprintCompanionFormat = 2
            executableSignature = [string](Get-AuthenticodeSignature -LiteralPath (Join-Path $stagedDirectory 'Nephren.exe')).Status
            assemblySignature = [string](Get-AuthenticodeSignature -LiteralPath (Join-Path $stagedDirectory 'Nephren.dll')).Status }
        build = [ordered]@{ createdUtc = [datetime]::UtcNow.ToString('o'); sdk = $sdk; configuration = 'Release'; runtimeIdentifier = 'win-x64'; selfContained = $true; frameworks = $frameworks }
        compatibilityBaseline = [ordered]@{ gameVersion = 'V2.8.2'; gameSteamBuild = '24816905'; editorVersion = 'V1.11'; editorSteamBuild = '24595650'; revalidatedByThisRelease = $false }
        releasePolicy = $releasePolicy
        validation = [ordered]@{ steps = @($steps.ToArray()); packageContents = 'passed'; packageStartup = 'pending'; hashes = 'SHA256SUMS.txt'
            environmentAcceptance = [ordered]@{ artifact = "$packageName-acceptance.zip"; standaloneRunner = $true; independentEnvironmentRevalidated = $false }
            notes = @(Get-Content (Join-Path $logs '04-desktop.log') | Where-Object { $_.StartsWith('INFO ') })
            storage = @(Get-Content (Join-Path $logs '03-core.log') | Where-Object { $_.StartsWith('INFO {') } | ForEach-Object { $_.Substring(5) | ConvertFrom-Json } | Where-Object { $_.PSObject.Properties.Name -contains 'storage' })
            blueprint = @(Get-Content (Join-Path $logs '03-core.log') | Where-Object { $_.StartsWith('INFO {') } | ForEach-Object { $_.Substring(5) | ConvertFrom-Json } | Where-Object { $_.PSObject.Properties.Name -contains 'blueprintPaste' } | ForEach-Object { $_.blueprintPaste })
            performance = @(Get-Content (Join-Path $logs '03-core.log') | Where-Object { $_.StartsWith('PERF ') } | ForEach-Object { $_.Substring(5) | ConvertFrom-Json }) }
    }
    $infoPath = Join-Path $stagedDirectory 'build-info.json'
    function Write-PackageMetadata {
        $info | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $infoPath -Encoding utf8NoBOM
        $hashes = foreach ($file in (Get-ChildItem -LiteralPath $stagedDirectory -Recurse -File | Sort-Object FullName)) {
            if ($file.FullName -eq (Join-Path $stagedDirectory 'SHA256SUMS.txt')) { continue }
            $relative = [IO.Path]::GetRelativePath($stagedDirectory, $file.FullName).Replace('\', '/')
            '{0}  {1}' -f (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash, $relative
        }
        $hashes | Set-Content -LiteralPath (Join-Path $stagedDirectory 'SHA256SUMS.txt') -Encoding utf8NoBOM
    }
    # Smoke-test an actual ZIP extraction before sealing the final metadata.
    Write-PackageMetadata
    [IO.Compression.ZipFile]::CreateFromDirectory($stagedDirectory, $stagedZip, [IO.Compression.CompressionLevel]::Optimal, $false)
    $unpacked = Join-Path $runRoot 'unpacked'
    [IO.Compression.ZipFile]::ExtractToDirectory($stagedZip, $unpacked)
    Invoke-DotnetStep '07-package-smoke' @('run', '--project', 'tests/Nephren.Desktop.Regression', '-c', 'Release', '--no-build', '--no-restore',
        '--', '--package', $unpacked, $commit, $version, '--evidence', (Join-Path $logs 'package-smoke')) -RequireCases
    Invoke-DotnetStep '08-library-repeat' @('run', '--project', 'tests/Nephren.Desktop.Regression', '-c', 'Release', '--no-build', '--no-restore',
        '--', '--package', $unpacked, $commit, $version, '--scenario', 'library', '--repeat', '20', '--evidence', (Join-Path $logs 'package-smoke')) -RequireCases
    & (Join-Path $PSScriptRoot 'Test-SelfUpdate.ps1') -PackageDirectory $unpacked -EvidenceDirectory (Join-Path $logs 'self-update') -BaselineDirectory $baselineDirectory -KeepFixture:$KeepIntermediates
    $steps.Add([pscustomobject]@{ name='09-self-update';exitCode=0;passedCases=1;log='self-update/self-update-result.json' })
    $info.validation.steps = @($steps.ToArray())
    $info.validation.packageStartup = 'passed: offline first startup, behavior sample, blueprint sample, public help, recovery center, configuration, protected corrupt configuration, ignored recovery startup, library double-click and keyboard opening'
    Write-PackageMetadata
    # Replace only this run's temporary ZIP. Previous published packages are never overwritten.
    [IO.File]::Delete($stagedZip)
    [IO.Compression.ZipFile]::CreateFromDirectory($stagedDirectory, $stagedZip, [IO.Compression.CompressionLevel]::Optimal, $false)
    $verified = Join-Path $runRoot 'verified'
    [IO.Compression.ZipFile]::ExtractToDirectory($stagedZip, $verified)
    & (Join-Path $PSScriptRoot 'Test-ReleasePackage.ps1') -PackageDirectory $verified -ExpectedCommit $commit -ExpectedVersion $version
    if ((& git rev-parse HEAD).Trim() -ne $commit -or @(& git status --porcelain --untracked-files=normal).Count -ne 0) {
        throw 'Source changed during release. Staged output and logs are retained; no release was finalized.'
    }
    Assert-LocksUnchanged
    $zipHash = (Get-FileHash -LiteralPath $stagedZip -Algorithm SHA256).Hash
    [IO.File]::WriteAllText("$stagedZip.sha256", "$zipHash  $packageName.zip`n")
    [IO.Directory]::Move($stagedDirectory, $finalDirectory)
    [IO.File]::Move($stagedZip, $finalZip)
    [IO.File]::Move("$stagedZip.sha256", "$finalZip.sha256")
    [IO.Directory]::Move($logs, "$finalDirectory-validation")
    $kit = Join-Path $runRoot "$packageName-acceptance"
    $baselineVersion = if ($null -ne $releasePolicy) { $releasePolicy.previousVersion.version } else { '0.3.0-preview.11' }
    & (Join-Path $PSScriptRoot 'New-AcceptanceKit.ps1') -PackageDirectory $finalDirectory -OutputDirectory $kit -BaselineDirectory $baselineDirectory -ReviewEvidenceDirectory $ReviewEvidenceDirectory
    foreach ($directory in @($kit, "$finalDirectory-acceptance")) {
        if (-not [IO.Path]::GetFullPath($directory).StartsWith([IO.Path]::GetFullPath($outputRoot) + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Acceptance move escaped the artifact root.' }
    }
    [IO.Directory]::Move($kit, "$finalDirectory-acceptance")
    [IO.File]::Move("$kit.zip", "$finalDirectory-acceptance.zip")
    [IO.File]::Move("$kit.zip.sha256", "$finalDirectory-acceptance.zip.sha256")
    Write-Host "`nRelease: $finalDirectory\Nephren.exe"
    Write-Host "ZIP: $finalZip"
    Write-Host "SHA256: $zipHash"
    Write-Host "Source: $commit"
    if (-not $KeepIntermediates) {
        $cleanupRoot = [IO.Path]::GetFullPath($runRoot)
        $artifactPrefix = [IO.Path]::GetFullPath($outputRoot) + [IO.Path]::DirectorySeparatorChar
        if (-not $cleanupRoot.StartsWith($artifactPrefix, [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($cleanupRoot) -notmatch '^\.release-[a-f0-9]{32}$') { throw 'Release cleanup escaped its owned run directory.' }
        try { Remove-Item -LiteralPath $cleanupRoot -Recurse -Force -ErrorAction Stop }
        catch { Write-Warning "Release passed; intermediate cleanup can be retried: $cleanupRoot. $($_.Exception.Message)" }
    }
}
finally { Pop-Location }
