#Requires -Version 7.2
[CmdletBinding(SupportsShouldProcess, ConfirmImpact = 'Medium')]
param(
    [string]$ArtifactsDirectory = (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts'),
    [switch]$Apply,
    [ValidateRange(0, 87600)][int]$MinimumAgeHours = 24,
    [ValidateRange(1, 50)][int]$KeepLatest = 2,
    [ValidateRange(1, 50)][int]$KeepLocalBuilds = 2,
    [switch]$IncludeFailedLocalBuilds,
    [ValidateRange(1, 50)][int]$KeepFailedLocalBuilds = 2,
    [string[]]$KeepVersion = @(),
    [string]$ReportPath,
    [switch]$PassThru
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
$root = [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetFullPath($ArtifactsDirectory))
if ([IO.Path]::GetFileName($root) -ne 'artifacts' -or -not (Test-Path -LiteralPath $root -PathType Container)) {
    throw 'Choose an existing directory named artifacts; repository and drive roots are not accepted.'
}
$prefix = $root + [IO.Path]::DirectorySeparatorChar
function Assert-SafePath([string]$Path, [switch]$AllowRoot) {
    $full = [IO.Path]::GetFullPath($Path)
    if (-not $full.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) -and -not ($AllowRoot -and $full -eq $root)) { throw "Path is outside artifacts: $full" }
    for ($item = $full; $item; $item = [IO.Path]::GetDirectoryName($item)) {
        if ((Test-Path -LiteralPath $item) -and ((Get-Item -LiteralPath $item -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Links are protected: $item" }
    }
    return $full
}
$null = Assert-SafePath $root -AllowRoot
$cutoff = [datetime]::UtcNow.AddHours(-$MinimumAgeHours)
$rows = [Collections.Generic.List[object]]::new()
$protectedVersions = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($version in $KeepVersion) { $null = $protectedVersions.Add($version) }
[xml]$project = Get-Content -LiteralPath (Join-Path $repo 'src/Nephren.Desktop/Nephren.Desktop.csproj') -Raw
$null = $protectedVersions.Add([string]$project.Project.PropertyGroup.Version)
$policy = Get-Content -LiteralPath (Join-Path $repo 'docs/release-policy.json') -Raw | ConvertFrom-Json
$null = $protectedVersions.Add([string]$policy.version)
$null = $protectedVersions.Add([string]$policy.previousVersion.version)
# Published baseline paths and the acceptance baseline are also kept unpacked.
foreach ($scriptName in @('Build-Release.ps1', 'Test-SelfUpdate.ps1', 'New-AcceptanceKit.ps1')) {
    foreach ($match in [regex]::Matches([IO.File]::ReadAllText((Join-Path $PSScriptRoot $scriptName)), 'Nephren-(\d+\.\d+\.\d+(?:-[A-Za-z]+\.\d+)?)-win-x64')) { $null = $protectedVersions.Add($match.Groups[1].Value) }
}
$releasePattern = '^Nephren-(\d+\.\d+\.\d+(?:-[A-Za-z]+\.\d+)?)-win-x64(?:-acceptance)?$'
$entries = @(Get-ChildItem -LiteralPath $root -Force)
$releases = @($entries | Where-Object { $_.PSIsContainer -and $_.Name -match $releasePattern } | ForEach-Object {
    $null = $_.Name -match $releasePattern; $version = $Matches[1]; $parts = $version -split '-', 2
    $pre = if ($parts.Length -eq 1) { @('stable', '0') } else { $parts[1] -split '\.', 2 }
    [pscustomobject]@{ Version = $version; Base = [version]$parts[0]; Channel = if ($pre[0] -eq 'stable') { 3 } elseif ($pre[0] -eq 'rc') { 2 } else { 1 }; Number = [long]$pre[1] }
})
foreach ($version in @($releases | Sort-Object Base, Channel, Number -Descending | Select-Object -ExpandProperty Version -Unique) | Select-Object -First $KeepLatest) { $null = $protectedVersions.Add($version) }
$active = @(Get-CimInstance Win32_Process | Where-Object { $_.ProcessId -ne $PID -and $_.Name -in @('Nephren.exe', 'dotnet.exe', 'pwsh.exe', 'powershell.exe') } | Select-Object ExecutablePath, CommandLine)
$lastActiveRead = [datetime]::UtcNow
function Test-Active([string]$Path) {
    if (([datetime]::UtcNow - $script:lastActiveRead).TotalSeconds -gt 5) {
        $script:active = @(Get-CimInstance Win32_Process | Where-Object { $_.ProcessId -ne $PID -and $_.Name -in @('Nephren.exe', 'dotnet.exe', 'pwsh.exe', 'powershell.exe') } | Select-Object ExecutablePath, CommandLine)
        $script:lastActiveRead = [datetime]::UtcNow
    }
    foreach ($process in $script:active) {
        if ($process.ExecutablePath -and ($process.ExecutablePath -eq $Path -or $process.ExecutablePath.StartsWith($Path + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase))) { return $true }
        if ($process.CommandLine -and $process.CommandLine.Contains($Path, [StringComparison]::OrdinalIgnoreCase)) { return $true }
    }
    return $false
}
function Get-Tree([string]$Path) {
    $null = Assert-SafePath $Path
    $pending = [Collections.Generic.Stack[IO.FileSystemInfo]]::new(); $pending.Push((Get-Item -LiteralPath $Path -Force))
    $files = [Collections.Generic.List[object]]::new(); $identity = [Collections.Generic.List[string]]::new()
    $bytes = 0L; $latest = (Get-Item -LiteralPath $Path -Force).LastWriteTimeUtc
    while ($pending.Count) {
        $current = $pending.Pop()
        if ($current.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Links are protected: $($current.FullName)" }
        if ($current.LastWriteTimeUtc -gt $latest) { $latest = $current.LastWriteTimeUtc }
        $relative = [IO.Path]::GetRelativePath($Path, $current.FullName)
        if ($current -is [IO.DirectoryInfo]) {
            $identity.Add("D:$relative")
            foreach ($child in $current.EnumerateFileSystemInfos()) { $pending.Push($child) }
        } else {
            $files.Add($current); $bytes += $current.Length
            $identity.Add("F:${relative}:$($current.Length):$($current.LastWriteTimeUtc.Ticks)")
        }
    }
    $fingerprint = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes((($identity | Sort-Object) -join "`n"))))
    return [pscustomobject]@{ Bytes = $bytes; Files = $files.ToArray(); Fingerprint = $fingerprint; Latest = $latest }
}
function Test-ArchiveCopy([string]$Directory, [string]$Archive, $Tree, [switch]$HashContents) {
    $null = Assert-SafePath $Archive
    $checksum = "$Archive.sha256"; $null = Assert-SafePath $checksum
    if (-not (Test-Path -LiteralPath $checksum -PathType Leaf)) { throw 'No archive checksum; keep this directory.' }
    $line = [IO.File]::ReadAllText($checksum).Trim()
    if ($line -notmatch '^([A-Fa-f0-9]{64})\s+(.+)$' -or $Matches[2] -ne [IO.Path]::GetFileName($Archive)) { throw 'Invalid archive checksum entry.' }
    if ((Get-FileHash -LiteralPath $Archive -Algorithm SHA256).Hash -ne $Matches[1]) { throw 'Archive checksum mismatch.' }
    $zip = [IO.Compression.ZipFile]::OpenRead($Archive)
    try {
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $files = @{}; foreach ($file in $Tree.Files) { $files[[IO.Path]::GetRelativePath($Directory, $file.FullName).Replace('\', '/')] = $file }
        foreach ($entry in $zip.Entries) {
            if ($entry.FullName.EndsWith('/')) { continue }
            if (-not $names.Add($entry.FullName) -or -not $files.ContainsKey($entry.FullName) -or $entry.Length -ne $files[$entry.FullName].Length) { throw 'Archive and directory contents differ.' }
            if (-not $HashContents) { continue }
            $stream = $entry.Open()
            try { $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) } finally { $stream.Dispose() }
            $localStream = [IO.File]::OpenRead($files[$entry.FullName].FullName)
            try { $localHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($localStream)) } finally { $localStream.Dispose() }
            if ($hash -ne $localHash) { throw 'Modified files are protected.' }
        }
        if ($names.Count -ne $files.Count) { throw 'Extra files are protected.' }
    } finally { $zip.Dispose() }
}
function Add-Candidate([string]$Path, [string]$Reason, [string]$Archive = '') {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $full = Assert-SafePath $Path
    if ($rows | Where-Object { $_.Path -eq $full -or $full.StartsWith($_.Path + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) }) { return }
    $row = [pscustomobject]@{ Path = $full; Reason = $Reason; Archive = $Archive; Bytes = 0L; Fingerprint = ''; Status = 'protected'; Detail = '' }
    try {
        $tree = Get-Tree $full; $row.Bytes = $tree.Bytes; $row.Fingerprint = $tree.Fingerprint
        if ($tree.Latest -gt $cutoff) { throw 'Recent content; wait for MinimumAgeHours.' }
        if (Test-Active $full) { throw 'A running process references this path.' }
        if ($Archive) { Test-ArchiveCopy $full $Archive $tree }
        $row.Status = 'candidate'
        if ($Archive) { $row.Detail = 'Per-file content hashes are verified before deletion.' }
    } catch { $row.Detail = $_.Exception.Message }
    $rows.Add($row)
}
foreach ($entry in $entries) {
    if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        $rows.Add([pscustomobject]@{ Path = $entry.FullName; Reason = 'Unknown or linked content'; Archive = ''; Bytes = 0L; Fingerprint = ''; Status = 'protected'; Detail = 'Links are not followed.' })
        continue
    }
    if ($entry.PSIsContainer -and $entry.Name -match '^\.release-[a-f0-9]{32}$') {
        # Retain validation logs, screenshots, fixture inputs and diagnostic evidence.
        foreach ($child in Get-ChildItem -LiteralPath $entry.FullName -Force) {
            if ($child.PSIsContainer -and $child.Name -match '^Nephren-\d+\.\d+\.\d+.*-win-x64-acceptance$') {
                foreach ($payload in @('application', 'runner')) { Add-Candidate (Join-Path $child.FullName $payload) 'Acceptance staging runtime payload; evidence retained' }
                continue
            }
            if ($child.Name -in @('unpacked', 'verified') -or $child.Name -match '^Nephren-\d+\.\d+\.\d+.*-win-x64(?:-acceptance)?(?:\.zip(?:\.sha256)?)?$') { Add-Candidate $child.FullName 'Release staging payload' }
        }
    } elseif ($entry.PSIsContainer -and $entry.Name -match $releasePattern) {
        $version = $Matches[1]
        if (-not $protectedVersions.Contains($version) -and (Test-Path -LiteralPath ($entry.FullName + '.zip'))) { Add-Candidate $entry.FullName 'Verified duplicate of retained ZIP' ($entry.FullName + '.zip') }
    }
}
$local = Join-Path $root 'local'
if (Test-Path -LiteralPath $local) {
    # The safe walk rejects junctions before following any local build directories.
    $localTree = Get-Tree $local
    $builds = @($localTree.Files | Where-Object Name -eq 'local-build.json' | Sort-Object LastWriteTimeUtc -Descending)
    for ($index = 0; $index -lt $builds.Count; $index++) {
        $run = $builds[$index].DirectoryName
        Add-Candidate (Join-Path $run 'build') 'Rebuildable local compiler output'
        Add-Candidate (Join-Path $run 'validation/unpacked') 'Local ZIP smoke-test extraction'
        Add-Candidate (Join-Path $run 'validation/candidate.zip') 'Intermediate local ZIP'
        if ($index -ge $KeepLocalBuilds) {
            $archives = @(Get-ChildItem -LiteralPath $run -File -Filter '*-win-x64-local.zip')
            if ($archives.Count -eq 1) { Add-Candidate (Join-Path $run 'app') 'Verified older local application; ZIP retained' $archives[0].FullName }
        }
    }
    if ($IncludeFailedLocalBuilds) {
        # A failed run has no sealed package. Never remove its app, fixture or evidence.
        # Only known compiler/extraction payloads with a source manifest are eligible.
        $failed = @(Get-ChildItem -LiteralPath $local -Directory | Where-Object {
            $_.Name -match '^Nephren-\d+\.\d+\.\d+(?:-[A-Za-z]+\.\d+)?-local-\d{8}-\d{6}$' -and
            -not (Test-Path -LiteralPath (Join-Path $_.FullName 'local-build.json')) -and
            (Test-Path -LiteralPath (Join-Path $_.FullName 'validation/source-files.sha256') -PathType Leaf)
        } | Sort-Object Name -Descending)
        for ($index = $KeepFailedLocalBuilds; $index -lt $failed.Count; $index++) {
            $run = $failed[$index].FullName
            $manifest = @(Get-Content -LiteralPath (Join-Path $run 'validation/source-files.sha256'))
            if ($manifest.Count -eq 0 -or @($manifest | Where-Object { $_ -notmatch '^[A-Fa-f0-9]{64}  [^\r\n]+$' }).Count -gt 0) { continue }
            Add-Candidate (Join-Path $run 'build') 'Older failed local compiler output; failure evidence and app retained'
            Add-Candidate (Join-Path $run 'validation/unpacked') 'Older failed local extraction; failure evidence and app retained'
            Add-Candidate (Join-Path $run 'validation/candidate.zip') 'Older failed local intermediate ZIP; failure evidence and app retained'
        }
    }
}
$reportFull = $null
if ($ReportPath) {
    $reportFull = [IO.Path]::GetFullPath($ReportPath)
    if ($rows | Where-Object { $reportFull -eq $_.Path -or $reportFull.StartsWith($_.Path + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) }) { throw 'Save the report outside cleanup candidates.' }
}
$deleted = 0L; $lease = $null
try {
    if ($Apply) { $lock = Join-Path $root '.cleanup.lock'; $null = Assert-SafePath $lock; $lease = [IO.FileStream]::new($lock, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None) }
    foreach ($row in $rows | Where-Object Status -eq 'candidate') {
        if (-not $Apply) { continue }
        try {
            $full = Assert-SafePath $row.Path
            if (Test-Active $full) { throw 'A running process now references this path; skipped.' }
            $tree = Get-Tree $full
            if ($tree.Fingerprint -ne $row.Fingerprint) { throw 'Content changed after planning; skipped.' }
            if ($row.Archive) { Test-ArchiveCopy $full $row.Archive $tree -HashContents }
            if ($PSCmdlet.ShouldProcess($full, 'Delete reviewed artifacts payload')) {
                Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction Stop
                $row.Status = 'deleted'; $deleted += $row.Bytes
            }
        } catch { $row.Status = 'failed'; $row.Detail = $_.Exception.Message }
    }
} finally { if ($lease) { $lease.Dispose() } }
$candidateBytes = 0L
foreach ($row in $rows | Where-Object { $_.Status -in @('candidate', 'deleted') }) { $candidateBytes += $row.Bytes }
$report = [pscustomobject]@{ Root = $root; Applied = [bool]$Apply; CreatedUtc = [datetime]::UtcNow.ToString('o'); KeptVersions = @($protectedVersions | Sort-Object); KeptLatestLocalBuilds = $KeepLocalBuilds; IncludedFailedLocalBuilds = [bool]$IncludeFailedLocalBuilds; KeptLatestFailedLocalBuilds = $KeepFailedLocalBuilds; CandidateBytes = $candidateBytes; DeletedBytes = $deleted; Entries = $rows.ToArray() }
if ($ReportPath) {
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($reportFull)) | Out-Null
    $report | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $reportFull -Encoding utf8NoBOM
}
$rows | Select-Object Status, @{n='GiB';e={[math]::Round($_.Bytes / 1GB, 3)}}, Reason, Path, Detail | Format-Table -AutoSize | Out-Host
Write-Host ("{0}: {1:N2} GiB eligible; {2:N2} GiB deleted. Archives and validation evidence are retained." -f $(if ($Apply) { 'Cleanup' } else { 'Preview only' }), ($report.CandidateBytes / 1GB), ($deleted / 1GB))
if ($PassThru) { $report }
