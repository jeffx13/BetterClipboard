<#
.SYNOPSIS
  pwsh dev/merge-upstream.ps1 [TAG]
  Merges upstream's newest release tag (or TAG, such as v0.2.16) into the current branch, then builds and runs the tests.
#>
param([string]$Tag)
if ($Tag -in '--help', '-h', '/?') { Get-Help $PSCommandPath -Detailed; return }
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
# Asked and fetched from upstream: a local tag of the same name can be this fork's own release.
if (-not $Tag) { $Tag = git ls-remote --tags --refs --sort=-v:refname upstream 'v*' | ForEach-Object { ($_ -split '/')[-1] } | Where-Object { $_ -notmatch '-' } | Select-Object -First 1 }
git fetch --quiet --no-tags upstream "refs/tags/$Tag"
if ($LASTEXITCODE) { throw "Upstream has no tag '$Tag', or it can't be reached." }
git merge --no-edit FETCH_HEAD
if ($LASTEXITCODE) { throw "Merging $Tag stopped on conflicts: resolve them and commit, then build and test." }
dotnet build BetterClipboard.sln --nologo -v quiet
if ($LASTEXITCODE) { throw 'The build failed.' }
dotnet test --solution BetterClipboard.sln --no-build
if ($LASTEXITCODE) { throw 'Tests failed.' }
"Merged $Tag; the build and the tests pass."
