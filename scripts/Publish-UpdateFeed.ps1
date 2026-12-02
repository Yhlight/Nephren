#Requires -Version 7.2
[CmdletBinding()]
param([switch]$Publish)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repoRoot = Split-Path $PSScriptRoot -Parent
$outputRoot = Join-Path $repoRoot 'artifacts/update-feed'
[IO.Directory]::CreateDirectory($outputRoot) | Out-Null
function Invoke-GhJson([string[]]$Arguments) {
    $result = & gh @Arguments
    if ($LASTEXITCODE -ne 0) { throw "GitHub request failed: $($Arguments[0])" }
    return ($result -join "`n" | ConvertFrom-Json -Depth 64)
}
$releasePath = Join-Path $outputRoot 'releases.json'
$json = & gh api --paginate --slurp 'repos/Yhlight/Nephren/releases?per_page=100'
if ($LASTEXITCODE -ne 0) { throw 'Cannot read published releases.' }
[IO.File]::WriteAllText($releasePath, ($json -join "`n"))
$feedPath = Join-Path $outputRoot 'win-x64.json'
& dotnet run --project (Join-Path $repoRoot 'tools/Nephren.UpdateFeed') -c Release -- $releasePath $feedPath
if ($LASTEXITCODE -ne 0) { throw 'Update index generation failed.' }
if (-not $Publish) { Write-Output "Validated index: $feedPath"; return }

$refs = Invoke-GhJson -Arguments @('api','repos/Yhlight/Nephren/git/matching-refs/heads/updates')
$existing = @($refs | Where-Object { $null -ne $_ -and $_.ref -eq 'refs/heads/updates' })
$previous = if ($existing.Count -gt 0) { [string]$existing[0].object.sha } else { $null }
function Send-Json([string]$Endpoint, [string]$Method, $Body) {
    $bodyPath = Join-Path $outputRoot ('request-' + [guid]::NewGuid().ToString('N') + '.json')
    [IO.File]::WriteAllText($bodyPath, ($Body | ConvertTo-Json -Depth 64))
    return Invoke-GhJson -Arguments @('api', $Endpoint, '--method', $Method, '--input', $bodyPath)
}
$tree = Send-Json 'repos/Yhlight/Nephren/git/trees' 'POST' @{ tree = @(@{ path='win-x64.json'; mode='100644'; type='blob'; content=[IO.File]::ReadAllText($feedPath) }) }
$body = @{ message='Refresh Windows update index'; tree=$tree.sha; parents=@() }
if ($previous) { $body.parents = @($previous) }
$commit = Send-Json 'repos/Yhlight/Nephren/git/commits' 'POST' $body
if ($previous) { $null = Send-Json 'repos/Yhlight/Nephren/git/refs/heads/updates' 'PATCH' @{ sha=$commit.sha; force=$false } }
else { $null = Send-Json 'repos/Yhlight/Nephren/git/refs' 'POST' @{ ref='refs/heads/updates'; sha=$commit.sha } }
Write-Output "Published update index: $($commit.sha)"
