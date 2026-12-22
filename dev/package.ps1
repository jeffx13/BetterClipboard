<#
.SYNOPSIS
    Builds what a release holds: a zip per architecture, which runs without .NET installed, and SHA256SUMS.txt.
.EXAMPLE
    pwsh dev/package.ps1 0.2.16
.EXAMPLE
    pwsh dev/package.ps1 0.0.0-test -Architectures x64 -Out artifacts/test
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+([-+][0-9A-Za-z.-]+)?$')] [string] $Version,
    [ValidateSet('x64', 'arm64')] [string[]] $Architectures = @('x64', 'arm64'),
    [string] $Out = 'artifacts/release'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$Out = [IO.Path]::GetFullPath($Out, $root)
New-Item -ItemType Directory -Force $Out | Out-Null

$sums = foreach ($architecture in $Architectures) {
    $files = "$root/artifacts/publish/$architecture"
    if (Test-Path $files) { Remove-Item -Recurse -Force $files }

    # The app first: bclip shares its libraries and .NET.
    foreach ($project in 'App', 'Cli') {
        dotnet publish "$root/src/BetterClipboard.$project/BetterClipboard.$project.csproj" -c Release -r "win-$architecture" `
            --self-contained "-p:Platform=$architecture" "-p:Version=$Version" -o $files -nologo -v:q | Out-Host
        if ($LASTEXITCODE) { throw "Publishing $project for $architecture failed." }
    }

    $zip = "$Out/BetterClipboard-$Version-win-$architecture.zip"
    Remove-Item $zip -ErrorAction Ignore
    [IO.Compression.ZipFile]::CreateFromDirectory($files, $zip, 'SmallestSize', $false)
    Write-Host ('{0} ({1:n1} MB)' -f $zip, ((Get-Item $zip).Length / 1MB))
    '{0}  {1}' -f (Get-FileHash $zip).Hash.ToLowerInvariant(), (Split-Path $zip -Leaf)
}
[IO.File]::WriteAllText("$Out/SHA256SUMS.txt", ($sums -join "`n") + "`n")
