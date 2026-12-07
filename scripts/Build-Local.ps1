#Requires -Version 7.2
[CmdletBinding()]
param([string]$OutputRoot = 'artifacts/local', [switch]$KeepIntermediates)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
$repo = Split-Path $PSScriptRoot -Parent
Push-Location $repo
try {
    $commit = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Cannot identify the Git baseline.' }
    [xml]$project = Get-Content src/Nephren.Desktop/Nephren.Desktop.csproj -Raw
    $version = [string]$project.Project.PropertyGroup.Version
    $output = [IO.Path]::GetFullPath((Join-Path $repo $OutputRoot))
    $run = Join-Path $output ('Nephren-' + $version + '-local-' + [datetime]::UtcNow.ToString('yyyyMMdd-HHmmss'))
    if (Test-Path -LiteralPath $run) { throw 'Use a new local build directory.' }
    $logs = Join-Path $run 'validation'; $build = Join-Path $run 'build'; $app = Join-Path $run 'app'
    New-Item -ItemType Directory -Path $logs -Force | Out-Null
    function Source-Manifest {
        $paths = @(& git ls-files --cached --others --exclude-standard) | Sort-Object -Unique
        $rows = foreach ($path in $paths) { if (Test-Path -LiteralPath $path -PathType Leaf) { '{0}  {1}' -f (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash, $path } }
        return ($rows -join "`n")
    }
    $source = Source-Manifest
    $sourceHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($source)))
    $source | Set-Content -LiteralPath (Join-Path $logs 'source-files.sha256') -Encoding utf8NoBOM
    $steps = [Collections.Generic.List[object]]::new()
    function Run-Dotnet([string]$Name, [string[]]$Arguments) {
        Write-Host "[$Name] dotnet $($Arguments -join ' ')"
        $lines = [Collections.Generic.List[string]]::new()
        & dotnet @Arguments 2>&1 | ForEach-Object { $line = $_.ToString(); $lines.Add($line); Write-Host $line }
        $code = $LASTEXITCODE
        [IO.File]::WriteAllLines((Join-Path $logs "$Name.log"), $lines)
        $steps.Add([ordered]@{ name=$Name; exitCode=$code; passedCases=@($lines | Where-Object { $_ -match '^PASS ' }).Count })
        if ($code -ne 0) { throw "$Name failed; logs: $logs" }
    }
    $isolated = @('--artifacts-path', $build, '-c', 'Release', '-p:RestoreLockedMode=true')
    Run-Dotnet 'core' (@('run','--project','tests/Nephren.Regression') + $isolated)
    Run-Dotnet 'desktop' (@('run','--project','tests/Nephren.Desktop.Regression') + $isolated)
    Run-Dotnet 'publish' (@('publish','src/Nephren.Desktop','--artifacts-path',$build,'-c','Release','-r','win-x64','--self-contained','true','-o',$app,'-p:RestoreLockedMode=true','-p:IncludeSourceRevisionInInformationalVersion=false','-p:DebugType=None','-p:CopyOutputSymbolsToPublishDirectory=false',"-p:InformationalVersion=$version+$commit"))
    $runtime = Get-Content (Join-Path $app 'Nephren.runtimeconfig.json') -Raw | ConvertFrom-Json
    if (@($runtime.runtimeOptions.includedFrameworks).Count -lt 2) { throw 'Local package is not self-contained.' }
    $dirty = @(& git status --porcelain --untracked-files=normal).Count -gt 0
    $info = [ordered]@{ schemaVersion=1;version=$version;source=[ordered]@{commit=$commit;dirty=$dirty;fingerprint=$sourceHash};distribution=[ordered]@{channel='local';remotePublished=$false};build=[ordered]@{createdUtc=[datetime]::UtcNow.ToString('o');runtimeIdentifier='win-x64';selfContained=$true};validation=[ordered]@{steps=@($steps.ToArray());packageStartup='pending'} }
    function Write-Metadata {
        $info | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $app 'build-info.json') -Encoding utf8NoBOM
        $hashes = foreach ($file in Get-ChildItem -LiteralPath $app -Recurse -File | Sort-Object FullName) {
            if ($file.Name -eq 'SHA256SUMS.txt') { continue }
            '{0}  {1}' -f (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash, [IO.Path]::GetRelativePath($app,$file.FullName).Replace('\','/')
        }
        $hashes | Set-Content -LiteralPath (Join-Path $app 'SHA256SUMS.txt') -Encoding utf8NoBOM
    }
    Write-Metadata
    $candidate = Join-Path $logs 'candidate.zip'; $unpacked = Join-Path $logs 'unpacked'
    [IO.Compression.ZipFile]::CreateFromDirectory($app,$candidate,[IO.Compression.CompressionLevel]::Optimal,$false)
    [IO.Compression.ZipFile]::ExtractToDirectory($candidate,$unpacked)
    Run-Dotnet 'startup' (@('run','--project','tests/Nephren.Desktop.Regression','--artifacts-path',$build,'-c','Release','--no-build','--no-restore','--','--package',$unpacked,$commit,$version,'--evidence',(Join-Path $logs 'startup')))
    if ((Source-Manifest) -cne $source) { throw 'Source changed during the local build; rerun against the final source.' }
    $info.validation.steps = @($steps.ToArray()); $info.validation.packageStartup = "passed: actual ZIP extraction and $($steps[-1].passedCases) startup scenarios"; Write-Metadata
    $zip = Join-Path $run ("Nephren-$version-win-x64-local.zip")
    [IO.Compression.ZipFile]::CreateFromDirectory($app,$zip,[IO.Compression.CompressionLevel]::Optimal,$false)
    $zipHash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
    "$zipHash  $([IO.Path]::GetFileName($zip))" | Set-Content -LiteralPath "$zip.sha256" -Encoding utf8NoBOM
    $result = [ordered]@{version=$version;application=(Join-Path $app 'Nephren.exe');zip=$zip;zipSha256=$zipHash;sourceFingerprint=$sourceHash;validation=$logs;remotePublished=$false}
    $result | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $run 'local-build.json') -Encoding utf8NoBOM
    if (-not $KeepIntermediates) {
        $runPrefix = [IO.Path]::GetFullPath($run) + [IO.Path]::DirectorySeparatorChar
        foreach ($intermediate in @($build, $unpacked, $candidate)) {
            $full = [IO.Path]::GetFullPath($intermediate)
            if (-not $full.StartsWith($runPrefix, [StringComparison]::OrdinalIgnoreCase)) { throw 'Local cleanup escaped its owned run directory.' }
            try { if (Test-Path -LiteralPath $full) { Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction Stop } }
            catch { Write-Warning "Local verification passed; intermediate cleanup can be retried: $full. $($_.Exception.Message)" }
        }
    }
    $result | ConvertTo-Json -Depth 5
}
finally { Pop-Location }
