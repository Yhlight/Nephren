#Requires -Version 7.2
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
Import-Module (Join-Path $PSScriptRoot 'CI.Process.psm1') -Force
$repo=Split-Path $PSScriptRoot -Parent
$root=Join-Path $repo ('artifacts/ci-process-tests/'+[guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force|Out-Null
$pwsh=(Get-Process -Id $PID).Path
function Assert([bool]$value,[string]$message) { if(-not $value) { throw $message } }
$exitScript=Join-Path $root 'exit code.ps1'
@('[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)','Write-Output "PASS streamed output"','Write-Output "中文日志保留"','[Console]::Error.WriteLine("error details retained")','exit 7')|Set-Content -LiteralPath $exitScript -Encoding utf8NoBOM
$log=Join-Path $root 'exit.log'
$result=Invoke-CIProcess -FilePath $pwsh -Arguments @('-NoProfile','-File',$exitScript) -LogPath $log -TimeoutSeconds 10
Assert ($result.exitCode -eq 7 -and $result.passedCases -eq 1 -and (Get-Content $log -Raw).Contains('error details retained') -and (Get-Content $log -Raw).Contains('中文日志保留')) 'Process logging or exit status was lost.'
Write-Output 'PASS CI process captures stdout stderr exit status and paths containing spaces'
$child=Join-Path $root 'child.ps1';$parent=Join-Path $root 'parent.ps1'
'Start-Sleep -Seconds 30'|Set-Content -LiteralPath $child -Encoding utf8NoBOM
@'
param([string]$Child,[string]$PidFile)
$start=[Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
$start.UseShellExecute=$false;$start.CreateNoWindow=$true
foreach($argument in @('-NoProfile','-File',$Child)) { $start.ArgumentList.Add($argument) }
$process=[Diagnostics.Process]::Start($start)
[IO.File]::WriteAllText($PidFile,[string]$process.Id)
Write-Output 'timeout child started'
Start-Sleep -Seconds 60
'@|Set-Content -LiteralPath $parent -Encoding utf8NoBOM
$pidFile=Join-Path $root 'child-pid.txt';$timedOut=$false
try { $null=Invoke-CIProcess -FilePath $pwsh -Arguments @('-NoProfile','-File',$parent,'-Child',$child,'-PidFile',$pidFile) -LogPath (Join-Path $root 'timeout.log') -TimeoutSeconds 2 }
catch [TimeoutException] { $timedOut=$true }
Assert ($timedOut -and (Get-Content (Join-Path $root 'timeout.log') -Raw).Contains('CI PROCESS FAILED:')) 'Timeout did not preserve partial output.'
Assert (Test-Path -LiteralPath $pidFile) 'Timeout child fixture did not start.'
$childProcess=Get-Process -Id ([int](Get-Content $pidFile)) -ErrorAction SilentlyContinue
Assert ($null -eq $childProcess -or $childProcess.HasExited) 'Timed out descendant remained running.'
Write-Output 'PASS CI timeout terminates its child process tree and retains partial failure logs'
$missing=Join-Path $repo ('artifacts/ci-'+[datetime]::UtcNow.Ticks+'-1')
$guard=Invoke-CIProcess -FilePath $pwsh -Arguments @('-NoProfile','-File',(Join-Path $PSScriptRoot 'Invoke-ReleaseCI.ps1'),'-Stage','Core','-RunDirectory',$missing) -LogPath (Join-Path $root 'guard.log') -TimeoutSeconds 10
Assert ($guard.exitCode -ne 0 -and -not (Test-Path -LiteralPath $missing) -and (Get-Content (Join-Path $root 'guard.log') -Raw).Contains('No prepared CI state')) 'An out-of-order stage created a package or bypassed context.'
Write-Output 'PASS CI stage order refuses unprepared state without creating or overwriting output'
