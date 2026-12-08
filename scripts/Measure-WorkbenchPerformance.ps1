#Requires -Version 7.2
[CmdletBinding()]
param([string]$OutputDirectory,[switch]$SkipSoak)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$repo=Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    if (-not $OutputDirectory) { $OutputDirectory=Join-Path $repo ('artifacts/workbench-performance/'+[datetime]::UtcNow.ToString('yyyyMMdd-HHmmss')) }
    $output=[IO.Path]::GetFullPath($OutputDirectory)
    if (Test-Path -LiteralPath $output) { throw 'Choose a new output directory.' }
    $commit=(& git rev-parse HEAD).Trim()
    $paths=@(& git ls-files --cached --others --exclude-standard) | Where-Object { $_ -match '^(src/|tests/|scripts/|global\.json$|Directory\.Build\.|Nephren\.slnx$)' } | Sort-Object -Unique
    function Manifest { return (($paths | ForEach-Object { (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash+'  '+$_ }) -join [Environment]::NewLine) }
    $source=Manifest
    & dotnet build tests/Nephren.Desktop.Regression -c Release -p:RestoreLockedMode=true --warnaserror
    if ($LASTEXITCODE -ne 0) { throw 'Measurement build failed.' }
    $mode=if($SkipSoak) { '--measure-workbench-probe' } else { '--measure-workbench' }
    & dotnet run --project tests/Nephren.Desktop.Regression -c Release --no-build -- $mode $output
    if ($LASTEXITCODE -ne 0) { throw 'Workbench measurements or release checks failed.' }
    if ((Manifest) -cne $source) { throw 'Source changed during measurement.' }
    $source | Set-Content -LiteralPath (Join-Path $output 'source-files.sha256') -Encoding utf8NoBOM
    [ordered]@{commit=$commit;dirty=[bool]@(& git status --porcelain);fingerprint=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($source)));report='workbench-performance.json'} |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'source.json') -Encoding utf8NoBOM
    Write-Host "Workbench performance evidence: $output"
} finally { Pop-Location }
