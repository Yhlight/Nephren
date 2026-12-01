#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [string]$ExpectedCommit,
    [string]$ExpectedVersion
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $PackageDirectory).Path
$info = Get-Content (Join-Path $root 'build-info.json') -Raw | ConvertFrom-Json
if ($info.schemaVersion -ne 1 -or $info.source.dirty -or $info.source.commit -notmatch '^[0-9a-f]{40}$') { throw 'Invalid source provenance.' }
if ($ExpectedCommit -and $info.source.commit -ne $ExpectedCommit) { throw 'Unexpected source commit.' }
if ($ExpectedVersion -and $info.version -ne $ExpectedVersion) { throw 'Unexpected package version.' }
$assembly = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $root 'Nephren.dll'))
if ($assembly.ProductVersion -ne "$($info.version)+$($info.source.commit)") { throw 'Assembly version differs from build metadata.' }
if ($info.validation.packageStartup -notlike 'passed:*') { throw 'Package startup verification was not completed.' }
if (@($info.validation.steps | Where-Object exitCode -ne 0).Count -ne 0) { throw 'Build metadata contains a failed check.' }
if ($info.version -match '-rc\.') {
    $policy = & (Join-Path $PSScriptRoot 'Test-ReleasePolicy.ps1') -ExpectedVersion $info.version -PolicyPath (Join-Path $root 'docs/release-policy.json')
    if (($policy | ConvertTo-Json -Depth 12 -Compress) -cne ($info.releasePolicy | ConvertTo-Json -Depth 12 -Compress)) { throw 'Packaged RC scope differs from build metadata.' }
}
$listed = [System.Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($line in Get-Content (Join-Path $root 'SHA256SUMS.txt')) {
    if ($line -notmatch '^([0-9A-F]{64})  (.+)$') { throw "Invalid checksum entry: $line" }
    $expected = $Matches[1]
    $relative = $Matches[2]
    $path = [IO.Path]::GetFullPath((Join-Path $root $relative))
    if (-not $path.StartsWith($root.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase) -or -not $listed.Add($path)) {
        throw "Invalid or duplicate checksum path: $relative"
    }
    if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $expected) { throw "Checksum mismatch: $relative" }
}
$files = @(Get-ChildItem -LiteralPath $root -Recurse -File)
if ($files.Count -ne $listed.Count + 1) { throw 'The package contains files missing from the checksum list.' }
foreach ($file in $files) {
    if ($file.FullName -ne (Join-Path $root 'SHA256SUMS.txt') -and -not $listed.Contains($file.FullName)) {
        throw "Unlisted package file: $($file.FullName)"
    }
}
Write-Host "PASS Package provenance and SHA-256 ($($listed.Count) files): $($info.version) $($info.source.commit)"
