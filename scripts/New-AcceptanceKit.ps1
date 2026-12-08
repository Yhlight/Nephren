#Requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$PackageDirectory, [Parameter(Mandatory)][string]$OutputDirectory, [string]$BaselineDirectory, [string]$ReviewEvidenceDirectory)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$repo = Split-Path $PSScriptRoot -Parent
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
foreach ($path in @($output,"$output.zip","$output.zip.sha256")) { if (Test-Path -LiteralPath $path) { throw "Refusing to overwrite acceptance evidence: $path" } }
& (Join-Path $PSScriptRoot 'Test-ReleasePackage.ps1') -PackageDirectory $package
$info = Get-Content -LiteralPath (Join-Path $package 'build-info.json') -Raw | ConvertFrom-Json
New-Item -ItemType Directory -Path $output | Out-Null
Push-Location $repo
try {
    $runnerCommit = (& git rev-parse HEAD).Trim()
    $runnerDirty = @(& git status --porcelain --untracked-files=normal).Count -ne 0
} finally { Pop-Location }
@{ applicationCommit=$info.source.commit; runnerCommit=$runnerCommit; runnerDirty=$runnerDirty; version=$info.version; createdUtc=[datetime]::UtcNow.ToString('o') } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'kit-build-info.json') -Encoding utf8NoBOM
Copy-Item -LiteralPath $package -Destination (Join-Path $output 'application') -Recurse
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Invoke-EnvironmentAcceptance.ps1') -Destination $output
Copy-Item -LiteralPath (Join-Path $repo 'docs/manual-environment-acceptance.md') -Destination (Join-Path $output 'manual-acceptance.md')
if ($ReviewEvidenceDirectory) {
    Copy-Item -LiteralPath (Resolve-Path -LiteralPath $ReviewEvidenceDirectory).Path -Destination (Join-Path $output 'review-evidence') -Recurse
}
$runner = Join-Path $output 'runner'
$coreProject = Join-Path $repo 'tests/Nephren.Regression'
$lockPath = Join-Path $coreProject 'packages.lock.json'
$before = (Get-FileHash -LiteralPath $lockPath -Algorithm SHA256).Hash
& dotnet restore $coreProject -r win-x64 -p:SelfContained=true --locked-mode
if ($LASTEXITCODE -ne 0) { throw 'Acceptance runner restore failed.' }
& dotnet publish $coreProject -c Release -r win-x64 --self-contained true --no-restore -warnaserror -p:RuntimeFrameworkVersion=10.0.15 "-p:InformationalVersion=$($info.version)+$($info.source.commit)" -p:IncludeSourceRevisionInInformationalVersion=false -p:DebugType=None -o $runner
if ($LASTEXITCODE -ne 0) { throw 'Acceptance runner publish failed.' }
if ((Get-FileHash -LiteralPath $lockPath -Algorithm SHA256).Hash -ne $before) { throw 'Acceptance runner dependency lock changed.' }
Copy-Item -LiteralPath (Join-Path $package 'licenses') -Destination (Join-Path $runner 'licenses') -Recurse
Copy-Item -LiteralPath (Join-Path $package 'LICENSE') -Destination $runner
Copy-Item -LiteralPath (Join-Path $package 'THIRD-PARTY-NOTICES.md') -Destination $runner
if ($BaselineDirectory -and (Test-Path -LiteralPath (Join-Path $BaselineDirectory 'Nephren.Core.dll'))) {
    New-Item -ItemType Directory -Path (Join-Path $output 'baseline') | Out-Null
    Copy-Item -LiteralPath (Join-Path $BaselineDirectory 'Nephren.Core.dll') -Destination (Join-Path $output 'baseline')
}
& (Join-Path $output 'Invoke-EnvironmentAcceptance.ps1') -OutputDirectory (Join-Path $output 'validation')
$hashes = foreach ($file in (Get-ChildItem -LiteralPath $output -File -Recurse | Sort-Object FullName)) {
    '{0}  {1}' -f (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash, [IO.Path]::GetRelativePath($output,$file.FullName).Replace('\','/')
}
$hashes | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding utf8NoBOM
[IO.Compression.ZipFile]::CreateFromDirectory($output,"$output.zip",[IO.Compression.CompressionLevel]::Optimal,$false)
'{0}  {1}' -f (Get-FileHash -LiteralPath "$output.zip" -Algorithm SHA256).Hash, [IO.Path]::GetFileName("$output.zip") | Set-Content -LiteralPath "$output.zip.sha256" -Encoding utf8NoBOM
Write-Host "Acceptance kit: $output.zip"
