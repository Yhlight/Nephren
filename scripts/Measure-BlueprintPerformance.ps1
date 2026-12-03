#Requires -Version 7.2
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ApplicationDirectory,
    [Parameter(Mandatory)][string]$GameDirectory,
    [Parameter(Mandatory)][string]$RealBlueprint,
    [Parameter(Mandatory)][string]$EvidenceDirectory,
    [string]$BaselineDirectory,
    [switch]$Resume
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$application = (Resolve-Path -LiteralPath $ApplicationDirectory).Path
$game = (Resolve-Path -LiteralPath $GameDirectory).Path
$real = (Resolve-Path -LiteralPath $RealBlueprint).Path
if ((Get-Content -LiteralPath $real -Raw | ConvertFrom-Json).frames.Count -ne 203) { throw 'The private comparison fixture must contain 203 steps.' }
$evidence = [IO.Path]::GetFullPath($EvidenceDirectory)
if ((Test-Path -LiteralPath $evidence) -and -not $Resume) { throw 'Use a new evidence directory, or explicitly resume verified results.' }
New-Item -ItemType Directory -Path $evidence -Force | Out-Null
& dotnet build (Join-Path $repo 'tools/Nephren.RenderProbe') -c Release -v:q
if ($LASTEXITCODE -ne 0) { throw 'Cannot build the render probe.' }
$probe = Join-Path $repo 'tools/Nephren.RenderProbe/bin/Release/net10.0-windows/Nephren.RenderProbe.dll'
$fixtures = @{ 203=$real }
foreach ($count in 500,1000) {
    $frames = @(for ($index=0; $index -lt $count; $index++) {
        @{ itemType=110; tilePositionOfsets=@([int]((98-[math]::Floor($index/32)*3)*100+1+($index%32)*3)); shouldPause=$false }
    })
    $path = Join-Path $evidence "towers-$count.aivjson"
    if (-not ($Resume -and (Test-Path -LiteralPath $path))) {
        @{ pauseDelayAmount=100; frames=$frames; miscItems=@() } | ConvertTo-Json -Depth 6 -Compress | Set-Content -LiteralPath $path -Encoding utf8NoBOM
    }
    $fixtures[$count] = $path
}
function Invoke-Probe([string]$Name,[string]$Directory,[string]$Fixture,[string[]]$Options) {
    $output = Join-Path $evidence "$Name.json"
    if ($Resume -and (Test-Path -LiteralPath $output)) {
        $cached = Get-Content -LiteralPath $output -Raw | ConvertFrom-Json
        if ($cached.applicationDirectory -ne [IO.Path]::GetFullPath($Directory) -or
            $cached.assemblySha256 -ne (Get-FileHash -LiteralPath (Join-Path $Directory 'Nephren.dll') -Algorithm SHA256).Hash -or
            $cached.blueprintSha256 -ne (Get-FileHash -LiteralPath $Fixture -Algorithm SHA256).Hash) { throw "Cached probe inputs changed: $Name" }
        return $cached
    }
    & dotnet $probe $Directory $Fixture $game $output @Options > (Join-Path $evidence "$Name.log") 2>&1
    if ($LASTEXITCODE -ne 0) { throw "Probe failed: $Name" }
    return Get-Content -LiteralPath $output -Raw | ConvertFrom-Json
}
$records = [Collections.Generic.List[object]]::new()
foreach ($count in 203,500,1000) { foreach ($dpi in '1','1.5','2') {
    $options = @('--hit-hover',"--dpi=$dpi")
    if ($count -ne 203 -or $dpi -ne '1') { $options += '--quick' }
    $on = Invoke-Probe "hover-$count-dpi$dpi-on" $application $fixtures[$count] $options
    $off = Invoke-Probe "hover-$count-dpi$dpi-off" $application $fixtures[$count] ($options+'--no-numbers')
    $onHover = @($on.measurements | Where-Object scenario -eq hover)[0]
    $offHover = @($off.measurements | Where-Object scenario -eq hover)[0]
    $extra = $onHover.p95RecordMs-$offHover.p95RecordMs
    $quickExtra = $extra; $expanded = $false
    # Sixteen quick samples make P95 effectively the maximum. Confirm a timing-only
    # screening miss once with the full warm-up and sample set; retain both records.
    if ($extra -gt 0.5 -and $onHover.layerChanges -eq 0 -and $options -contains '--quick') {
        $fullOptions = @($options | Where-Object { $_ -ne '--quick' })
        $on = Invoke-Probe "hover-$count-dpi$dpi-full-on" $application $fixtures[$count] $fullOptions
        $off = Invoke-Probe "hover-$count-dpi$dpi-full-off" $application $fixtures[$count] ($fullOptions+'--no-numbers')
        $onHover = @($on.measurements | Where-Object scenario -eq hover)[0]
        $offHover = @($off.measurements | Where-Object scenario -eq hover)[0]
        $extra = $onHover.p95RecordMs-$offHover.p95RecordMs; $expanded = $true
    }
    if ($extra -gt 0.5 -or $onHover.layerChanges -ne 0) { throw "Hover gate failed: $count / DPI$dpi" }
    $play = Invoke-Probe "playback-$count-dpi$dpi" $application $fixtures[$count] @('--playback',"--dpi=$dpi")
    if (-not $play.passed) { throw "Playback gate failed: $count / DPI$dpi" }
    $records.Add([ordered]@{steps=$count;dpi=[double]$dpi;extraHoverCpuP95Ms=$extra;initialQuickExtraMs=$quickExtra;expandedSamples=$expanded;hoverSamples=$onHover.measuredFrames;ordinaryLayerChanges=$onHover.layerChanges;playbackP95Ms=$play.p95UpdateMs;passed=$true;assemblySha256=$on.assemblySha256})
    Write-Host "PASS $count steps / DPI${dpi}: hover +$([math]::Round($extra,4)) ms; playback P95 $([math]::Round($play.p95UpdateMs,3)) ms"
} }
foreach ($count in 203,1000) {
    $result = Invoke-Probe "statistics-playback-$count" $application $fixtures[$count] @('--playback','--statistics','--dpi=1.5')
    if (-not $result.passed) { throw "Statistics playback gate failed: $count" }
    Write-Host "PASS active statistics/stages $count steps: P95 $([math]::Round($result.p95UpdateMs,3)) ms"
}
if ($BaselineDirectory) { $null = Invoke-Probe 'baseline-203-dpi1-on' (Resolve-Path -LiteralPath $BaselineDirectory).Path $real @('--hit-hover') }
$applicationInfo = Get-Content -LiteralPath (Join-Path $application 'build-info.json') -Raw | ConvertFrom-Json
[ordered]@{ sourceCommit=(& git -C $repo rev-parse HEAD).Trim(); applicationCommit=$applicationInfo.source.commit; version=$applicationInfo.version; probeSha256=(Get-FileHash -LiteralPath $probe -Algorithm SHA256).Hash; methodology='CPU/UI time, diagnostic DPI; no GPU FPS or real cross-display claim. Private real fixture excluded.'; matrix=$records.ToArray(); allPassed=$true } |
    ConvertTo-Json -Depth 12 | Set-Content -LiteralPath (Join-Path $evidence 'performance-summary.json') -Encoding utf8NoBOM
