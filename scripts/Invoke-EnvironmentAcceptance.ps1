#Requires -Version 5.1
[CmdletBinding()]
param(
    [string]$PackageDirectory,
    [string]$RunnerDirectory,
    [string]$BaselineDirectory,
    [string]$OutputDirectory = (Join-Path ([IO.Path]::GetTempPath()) ('Nephren-acceptance-' + [guid]::NewGuid().ToString('N'))),
    [switch]$PrepareManual
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
$scriptDirectory = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $PackageDirectory) { $PackageDirectory = Join-Path $scriptDirectory 'application' }
if (-not $RunnerDirectory) { $RunnerDirectory = Join-Path $scriptDirectory 'runner' }
if (-not $BaselineDirectory) { $BaselineDirectory = Join-Path $scriptDirectory 'baseline' }
$package = (Resolve-Path -LiteralPath $PackageDirectory).Path
$output = [IO.Path]::GetFullPath($OutputDirectory)
if (Test-Path -LiteralPath $output) { throw 'Choose a new output directory; existing evidence is never overwritten.' }
New-Item -ItemType Directory -Path $output | Out-Null
$version = Get-Content -LiteralPath (Join-Path $package 'build-info.json') -Raw | ConvertFrom-Json
$manual = Join-Path $output 'manual-work'
New-Item -ItemType Directory -Path $manual | Out-Null
$settings = Join-Path $manual 'settings.json'
@{ WorkOffline = $true; DataDirectory = (Join-Path $manual 'data') } | ConvertTo-Json | Set-Content -LiteralPath $settings -Encoding UTF8
Copy-Item -LiteralPath (Join-Path $package 'samples/IndustryDemo.lordjson') -Destination $manual
Copy-Item -LiteralPath (Join-Path $package 'samples/IndustryDemo.aivjson') -Destination $manual
$records = foreach ($name in @('Clean Windows without .NET/game/FFmpeg','Standard user complete workflow','100 percent DPI','150 percent DPI','200 percent DPI','Cross-display move and maximize','Multi-workspace raw input undo restart','Original audio subtitle expression apply clear rollback','0.3 RC upgrade and separate-copy rollback','Game construction population attack and behavior','Game original audio subtitle expression and removal rollback','Multi-hour editing memory and history','Game running while saving/deploying')) {
    [pscustomobject]@{ Scenario=$name; Status='Not executed'; Version=$version.version; Commit=$version.source.commit; Windows=[Environment]::OSVersion.VersionString; Privilege=''; DPI=''; Steps=''; ActualResult=''; Evidence='' }
}
$csvOptions = @{ LiteralPath = (Join-Path $output 'manual-records.csv'); Encoding = 'UTF8' }
if ($PSVersionTable.PSVersion.Major -lt 6) { $csvOptions.NoTypeInformation = $true }
$records | Export-Csv @csvOptions
if (-not $PrepareManual) {
    $runner = Join-Path $RunnerDirectory 'Nephren.Regression.exe'
    if (-not (Test-Path -LiteralPath $runner -PathType Leaf)) { throw 'The self-contained acceptance runner is missing. Use the complete acceptance ZIP.' }
    $arguments = @('--acceptance', (Join-Path $output 'automated'), '--package', $package)
    $baseline = Join-Path $BaselineDirectory 'Nephren.Core.dll'
    if (Test-Path -LiteralPath $baseline -PathType Leaf) { $arguments += @('--baseline-core', $baseline) }
    & $runner @arguments 2>&1 | Tee-Object -FilePath (Join-Path $output 'automated.log')
    if ($LASTEXITCODE -ne 0) { throw "Acceptance failed. Evidence: $output" }
}
Write-Host "Evidence: $output"
Write-Host "Manual fixture: $manual"
Write-Host 'Run the following command in PowerShell, then follow manual-acceptance.md and update manual-records.csv:'
Write-Host ('& ''{0}'' --settings ''{1}''' -f (Join-Path $package 'Nephren.exe').Replace("'","''"), $settings.Replace("'","''"))
