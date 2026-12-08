#Requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][ValidateSet('Prepare','Publish')][string]$Stage)
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
Set-StrictMode -Version Latest
if($Stage -eq 'Prepare') {
    $ErrorActionPreference = 'Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
    if ($env:SOURCE_RUN_ID -notmatch '^\d+$') { throw 'Invalid source run ID.' }
    $repo = $env:GITHUB_REPOSITORY
    $json = & gh api "repos/$repo/actions/runs/$env:SOURCE_RUN_ID"
    if ($LASTEXITCODE -ne 0) { throw 'Cannot inspect source verification run.' }
    $source = $json | ConvertFrom-Json
    if ($source.status -ne 'completed' -or $source.conclusion -ne 'success' -or
        $source.path -ne '.github/workflows/windows.yml' -or $source.head_branch -ne 'main' -or
        $source.head_repository.full_name -ne $repo -or $source.head_sha -notmatch '^[0-9a-f]{40}$') {
      throw 'Source must be a successful main-branch Windows release verification run.'
    }
    $commit = [string]$source.head_sha
    $download = Join-Path $env:RUNNER_TEMP 'verified-release'
    & gh run download $env:SOURCE_RUN_ID --repo $repo --name "Nephren-win-x64-$commit" --dir $download
    if ($LASTEXITCODE -ne 0) { throw 'Cannot download verified artifacts.' }
    $packages = @(Get-ChildItem -LiteralPath $download -File -Filter 'Nephren-*-win-x64.zip')
    if ($packages.Count -ne 1 -or $packages[0].Name -notmatch '^Nephren-(\d+\.\d+\.\d+-[A-Za-z0-9.-]+)-win-x64\.zip$') {
      throw 'Expected exactly one prerelease package.'
    }
    $version = $Matches[1]
    $name = "Nephren-$version-win-x64"
    $files = @("$name.zip", "$name.zip.sha256", "$name-acceptance.zip", "$name-acceptance.zip.sha256")
    foreach ($archive in @("$name.zip", "$name-acceptance.zip")) {
      $path = Join-Path $download $archive
      $checksum = (Get-Content -LiteralPath "$path.sha256" -Raw).Trim()
      if ($checksum -notmatch '^([0-9A-Fa-f]{64})\s+(.+)$' -or $Matches[2] -ne $archive) { throw 'Invalid archive checksum entry.' }
      if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $Matches[1]) { throw "Archive checksum mismatch: $archive" }
    }
    $unpacked = Join-Path $env:RUNNER_TEMP 'verified-application'
    Expand-Archive -LiteralPath (Join-Path $download "$name.zip") -DestinationPath $unpacked
    & ./scripts/Test-ReleasePackage.ps1 -PackageDirectory $unpacked -ExpectedCommit $commit -ExpectedVersion $version
    $info = Get-Content -LiteralPath (Join-Path $unpacked 'build-info.json') -Raw | ConvertFrom-Json
    foreach ($check in @('03-core', '04-desktop', '07-package-smoke', '08-library-repeat', '09-self-update')) {
      if (@($info.validation.steps | Where-Object { $_.name -eq $check -and $_.exitCode -eq 0 -and $_.passedCases -gt 0 }).Count -ne 1) {
        throw "Required release check missing: $check"
      }
    }
    if (-not $env:RELEASE_NOTES_FILE.StartsWith('docs/') -or $env:RELEASE_NOTES_FILE.Contains('..')) { throw 'Release notes must be a docs file.' }
    $notes = Join-Path $env:RUNNER_TEMP 'verified-release-notes.md'
    $notesText = & git show ($commit+':'+$env:RELEASE_NOTES_FILE)
    if($LASTEXITCODE -ne 0) { throw 'Release notes are absent from the verified commit.' }
    $notesText | Set-Content -LiteralPath $notes -Encoding utf8NoBOM
    @{ commit=$commit; version=$version; directory=$download; files=$files; notes=$notes } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $env:RUNNER_TEMP 'release-plan.json') -Encoding utf8NoBOM
} else {
    $ErrorActionPreference = 'Stop'
    $plan = Get-Content -LiteralPath (Join-Path $env:RUNNER_TEMP 'release-plan.json') -Raw | ConvertFrom-Json
    $tag = 'v' + $plan.version
    $repo = $env:GITHUB_REPOSITORY
    $reference = & gh api "repos/$repo/git/ref/tags/$tag"
    if ($LASTEXITCODE -ne 0) { throw 'Create the version tag at the verified commit before publishing.' }
    $reference = $reference | ConvertFrom-Json
    if ($reference.object.type -ne 'commit' -or $reference.object.sha -ne $plan.commit) { throw 'Version tag differs from the verified commit.' }
    & gh release view $tag --repo $repo *> $null
    if ($LASTEXITCODE -eq 0) { throw 'Release already exists; existing releases are never replaced.' }
    $assets = @($plan.files | ForEach-Object { Join-Path $plan.directory $_ })
    & gh release create $tag @assets --repo $repo --target $plan.commit --title "Nephren $($plan.version)" --notes-file $plan.notes --prerelease --latest=false --draft
    if ($LASTEXITCODE -ne 0) { throw 'Cannot create complete draft release.' }
    & gh release edit $tag --repo $repo --draft=false
    if ($LASTEXITCODE -ne 0) { throw 'Cannot publish verified draft.' }
    for ($attempt = 0; $attempt -lt 6; $attempt++) {
      & ./scripts/Publish-UpdateFeed.ps1 -Publish
      if ($LASTEXITCODE -ne 0) { throw 'Cannot refresh public update feed.' }
      $feed = Get-Content -LiteralPath 'artifacts/update-feed/win-x64.json' -Raw | ConvertFrom-Json
      if (@($feed.releases | Where-Object tag_name -eq $tag).Count -eq 1) { break }
      if ($attempt -eq 5) { throw 'Published version is missing from the update feed.' }
      Start-Sleep -Seconds 5
    }
}
