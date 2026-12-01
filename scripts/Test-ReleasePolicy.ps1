#Requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$ExpectedVersion, [string]$PolicyPath = (Join-Path (Split-Path $PSScriptRoot -Parent) 'docs/release-policy.json'))
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$policy = Get-Content -LiteralPath $PolicyPath -Raw | ConvertFrom-Json
if ($policy.schemaVersion -ne 1 -or $policy.version -ne $ExpectedVersion) { throw 'Release policy version does not match the application.' }
if (-not $policy.featureFreeze -or $policy.platform -ne 'Windows x64') { throw 'RC scope must be frozen for Windows x64.' }
if (@($policy.scope).Count -eq 0 -or @($policy.unverified).Count -eq 0) { throw 'RC supported and unverified scopes must both be explicit.' }
if ($policy.inheritedGameBaseline.revalidatedByThisRelease -ne $false) { throw 'This RC does not have fresh game evidence.' }
if ($policy.previousVersion.userValidation -notin @('pending', 'passed', 'failed')) { throw 'Previous-version validation status is invalid.' }
if ($policy.previousVersion.zipSha256 -notmatch '^[A-Fa-f0-9]{64}$') { throw 'Previous-version package fingerprint is missing.' }
if (@($policy.blockingIssues).Count -ne 0) { throw 'Resolve all recorded blocking issues before packaging an RC.' }
$policy
