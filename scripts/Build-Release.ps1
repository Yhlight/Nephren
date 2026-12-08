#Requires -Version 7.2
[CmdletBinding()]
param([switch]$VerifyOnly,[string]$BaselineCoreAssembly,[string]$ReviewEvidenceDirectory,[switch]$KeepIntermediates,[string]$OutputRoot='artifacts')
$ErrorActionPreference='Stop'
& (Join-Path $PSScriptRoot 'Invoke-ReleaseCI.ps1') -Stage All -VerifyOnly:$VerifyOnly -BaselineCoreAssembly $BaselineCoreAssembly -ReviewEvidenceDirectory $ReviewEvidenceDirectory -KeepIntermediates:$KeepIntermediates -OutputRoot $OutputRoot
