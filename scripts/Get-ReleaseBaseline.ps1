#Requires -Version 7.2
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$repo=Split-Path $PSScriptRoot -Parent
$policy=Get-Content -LiteralPath (Join-Path $repo 'docs/release-policy.json') -Raw | ConvertFrom-Json
$version=[string]$policy.previousVersion.version
if($version -notmatch '^\d+\.\d+\.\d+(?:-[A-Za-z]+\.\d+)?$') { throw 'Invalid baseline version.' }
$name="Nephren-$version-win-x64"
$fingerprint=[string]$policy.previousVersion.zipSha256
if($fingerprint -notmatch '^[A-Fa-f0-9]{64}$') { throw 'Invalid baseline fingerprint.' }
# Local builds may have the same version and different ZIP bytes. Preserve them and
# keep downloaded public baselines in their own hash-qualified directory.
$root=Join-Path $repo ('artifacts/release-baselines/'+$version+'-'+$fingerprint.Substring(0,12))
New-Item -ItemType Directory -Path $root -Force | Out-Null
$zip=Join-Path $root ($name+'.zip')
if(-not (Test-Path -LiteralPath $zip)) {
    foreach($candidate in @((Join-Path $repo ('artifacts/remote-'+$version+'/'+$name+'.zip')),(Join-Path $repo ('artifacts/'+$name+'.zip')))) {
        if((Test-Path -LiteralPath $candidate -PathType Leaf) -and (Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash -eq $fingerprint) {
            Copy-Item -LiteralPath $candidate -Destination $zip
            "$fingerprint  $name.zip" | Set-Content -LiteralPath ($zip+'.sha256') -Encoding utf8NoBOM
            break
        }
    }
}
if(-not (Test-Path -LiteralPath $zip)) {
    $download=Join-Path $root ('baseline-download-'+[guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $download | Out-Null
    & gh release download ('v'+$version) --repo Yhlight/Nephren --pattern ($name+'.zip*') --dir $download
    if($LASTEXITCODE -ne 0) { throw 'Cannot download the previous public release.' }
    $received=Join-Path $download ($name+'.zip')
    if((Get-FileHash -LiteralPath $received -Algorithm SHA256).Hash -ne $policy.previousVersion.zipSha256) { throw 'Downloaded baseline does not match the pinned fingerprint.' }
    [IO.File]::Move($received,$zip)
    Copy-Item -LiteralPath ($received+'.sha256') -Destination ($zip+'.sha256')
}
if((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash -ne $policy.previousVersion.zipSha256) { throw 'Baseline archive changed.' }
$directory=Join-Path $root $name
if(-not (Test-Path -LiteralPath $directory)) {
    $staging=Join-Path $root ('baseline-extract-'+[guid]::NewGuid().ToString('N'))
    [IO.Compression.ZipFile]::ExtractToDirectory($zip,$staging)
    & (Join-Path $PSScriptRoot 'Test-ReleasePackage.ps1') -PackageDirectory $staging -ExpectedVersion $version
    [IO.Directory]::Move($staging,$directory)
}
& (Join-Path $PSScriptRoot 'Test-ReleasePackage.ps1') -PackageDirectory $directory -ExpectedVersion $version
Write-Host "Verified public baseline: $directory"
[pscustomobject]@{Directory=$directory;Zip=$zip;Version=$version;Sha256=$fingerprint}
