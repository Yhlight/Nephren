Set-StrictMode -Version Latest

function Invoke-CIProcess {
    [CmdletBinding()]
    param([Parameter(Mandatory)][string]$FilePath,[string[]]$Arguments=@(),[Parameter(Mandatory)][string]$LogPath,
        [ValidateRange(1,3600)][int]$TimeoutSeconds=600)
    $ErrorActionPreference='Stop'
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($LogPath))) | Out-Null
    $writer=[IO.StreamWriter]::new($LogPath,$false,[Text.UTF8Encoding]::new($false));$writer.AutoFlush=$true
    $start=[Diagnostics.ProcessStartInfo]::new($FilePath)
    $start.UseShellExecute=$false;$start.CreateNoWindow=$true
    $start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
    $start.StandardOutputEncoding=$start.StandardErrorEncoding=[Text.UTF8Encoding]::new($false)
    foreach($argument in $Arguments) { $start.ArgumentList.Add($argument) }
    $process=[Diagnostics.Process]::new();$process.StartInfo=$start
    $clock=[Diagnostics.Stopwatch]::StartNew();$passed=0;$started=$false
    try {
        $started=$process.Start();if(-not $started) { throw "Cannot start $FilePath" }
        $streams=@($process.StandardOutput,$process.StandardError)|ForEach-Object { [pscustomobject]@{Reader=$_;Pending=$_.ReadLineAsync()} }
        while($true) {
            foreach($stream in $streams) {
                while($null -ne $stream.Pending -and $stream.Pending.IsCompleted) {
                    $line=$stream.Pending.GetAwaiter().GetResult()
                    if($null -eq $line) { $stream.Pending=$null;break }
                    $writer.WriteLine($line);Write-Host $line
                    if($line.StartsWith('PASS ')) { $passed++ }
                    $stream.Pending=$stream.Reader.ReadLineAsync()
                }
            }
            if($process.HasExited -and @($streams|Where-Object { $null -ne $_.Pending }).Count -eq 0) { break }
            if($clock.Elapsed.TotalSeconds -ge $TimeoutSeconds) {
                if(-not $process.HasExited) { $process.Kill($true);$null=$process.WaitForExit(5000) }
                throw [TimeoutException]::new("$FilePath exceeded ${TimeoutSeconds}s; its process tree was terminated. Partial log: $LogPath")
            }
            Start-Sleep -Milliseconds 20
        }
        $process.WaitForExit()
        [pscustomobject]@{exitCode=$process.ExitCode;passedCases=$passed;elapsedMs=$clock.ElapsedMilliseconds}
    } catch {
        $writer.WriteLine('CI PROCESS FAILED: '+$_.Exception.Message)
        if($started -and -not $process.HasExited) { $process.Kill($true);$null=$process.WaitForExit(5000) }
        throw
    } finally { $writer.Dispose();$process.Dispose() }
}
Export-ModuleMember -Function Invoke-CIProcess
