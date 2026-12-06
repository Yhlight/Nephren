#Requires -Version 7.2
[CmdletBinding()]
param([string]$OutputDirectory, [switch]$SkipRegression)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    if (-not $OutputDirectory) { $OutputDirectory = Join-Path $repo ('artifacts/0.4-preparation/' + [datetime]::UtcNow.ToString('yyyyMMdd-HHmmss') + '-' + [guid]::NewGuid().ToString('N').Substring(0,6)) }
    $output = [IO.Path]::GetFullPath($OutputDirectory)
    if (Test-Path -LiteralPath $output) { throw 'Choose a new output directory; existing evidence is never overwritten.' }
    New-Item -ItemType Directory -Path $output | Out-Null
    function Git-Value([string[]]$Arguments) {
        $value = & git @Arguments
        if ($LASTEXITCODE -ne 0) { throw "Git failed: $($Arguments -join ' ')" }
        return ($value -join "`n").Trim()
    }
    function Source-Manifest {
        $paths = @(Git-Value @('ls-files','--cached','--others','--exclude-standard')) -split "`n" |
            Where-Object { $_ -match '^(src/|tests/|scripts/|global\.json$|Directory\.Build\.|Nephren\.slnx$)' } | Sort-Object -Unique
        return (($paths | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash, $_ }) -join "`n")
    }
    $commit = Git-Value @('rev-parse','HEAD')
    $baseline = Git-Value @('rev-parse','v0.3.0-rc.1^{commit}')
    $runtimeChanges = Git-Value @('diff','--name-only','v0.3.0-rc.1','--','src','global.json','Directory.Build.props','Nephren.slnx')
    $source = Source-Manifest
    $source | Set-Content -LiteralPath (Join-Path $output 'source-files.sha256') -Encoding utf8NoBOM
    $steps = [Collections.Generic.List[object]]::new()
    function Run-Dotnet([string]$Name, [string[]]$Arguments) {
        $lines = [Collections.Generic.List[string]]::new()
        & dotnet @Arguments 2>&1 | ForEach-Object { $line = $_.ToString(); $lines.Add($line); Write-Host $line }
        $code = $LASTEXITCODE
        [IO.File]::WriteAllLines((Join-Path $output "$Name.log"), $lines)
        $steps.Add([ordered]@{ name=$Name; exitCode=$code; passedCases=@($lines | Where-Object { $_ -match '^PASS ' }).Count })
        if ($code -ne 0) { throw "$Name failed; logs: $output" }
    }
    Run-Dotnet 'restore' @('restore','Nephren.slnx','--locked-mode')
    Run-Dotnet 'build' @('build','Nephren.slnx','-c','Release','--no-restore','--warnaserror')
    if (-not $SkipRegression) {
        Run-Dotnet 'core' @('run','--project','tests/Nephren.Regression','-c','Release','--no-build','--no-restore')
        Run-Dotnet 'desktop' @('run','--project','tests/Nephren.Desktop.Regression','-c','Release','--no-build','--no-restore')
    }
    Run-Dotnet 'workspace-observations' @('run','--project','tests/Nephren.Desktop.Regression','-c','Release','--no-build','--no-restore','--','--workspace-baseline',(Join-Path $output 'workspace-observations.json'))
    if ((Source-Manifest) -cne $source) { throw 'Test or application sources changed during collection; rerun against the final source.' }
    $observations = Get-Content -LiteralPath (Join-Path $output 'workspace-observations.json') -Raw | ConvertFrom-Json
    $result = [ordered]@{
        kind='Nephren040Preparation';schemaVersion=1;createdUtc=[datetime]::UtcNow.ToString('o');
        source=[ordered]@{head=$commit;dirty=[bool](Git-Value @('status','--porcelain','--untracked-files=normal'));baselineTag='v0.3.0-rc.1';baselineCommit=$baseline;runtimeChangedFromRc=[bool]$runtimeChanges;runtimeChangedPaths=@($runtimeChanges -split "`n" | Where-Object { $_ });fingerprint=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($source)))};
        steps=@($steps.ToArray());regressionSkipped=[bool]$SkipRegression;
        observations=[ordered]@{targetMet=$observations.targetMet;targetNotMet=$observations.targetNotMet;protectedDataChecks=$observations.protectedDataChecks;report='workspace-observations.json'};
        scope='Preparation evidence only. Unmet 0.4 targets are recorded, not accepted or silently skipped. No package or publication.'
    }
    $result | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath (Join-Path $output 'preparation-result.json') -Encoding utf8NoBOM
    Write-Host "Preparation evidence: $output"
    $result | ConvertTo-Json -Depth 6
} finally { Pop-Location }
