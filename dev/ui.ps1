<#
.SYNOPSIS
    Runs the app's screens on a desktop that is never shown and saves pictures of them. Whoever works on this PC notices nothing.
.EXAMPLE
    pwsh -NoProfile -File dev/ui.ps1 panel,settings
    Builds the app, runs both scenarios (dev/ui/Scenarios.cs), leaves their pictures in artifacts/ui and names those that look
    different from the last ones there.
.EXAMPLE
    pwsh -NoProfile -File dev/ui.ps1 -NoBuild -Out artifacts/ui-before
    Runs every scenario on the last build.
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    # PowerShell hands "panel,settings" on as two arguments, other shells as one.
    [Parameter(ValueFromRemainingArguments)] [string[]] $Scenario,
    [string] $Out = 'artifacts/ui',
    [switch] $NoBuild,
    [int] $Processes = 4
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$Out = [IO.Path]::GetFullPath($Out, $root)

# What this script starts inherits it.
[Diagnostics.Process]::GetCurrentProcess().PriorityClass = 'BelowNormal'
if (-not $NoBuild) {
    # Through the solution, as in check.ps1: on its own, the app would build its libraries a second time for another platform.
    $errors = dotnet build "$root/BetterClipboard.sln" '-t:src\BetterClipboard_App;src\BetterClipboard_Cli' -c Debug -p:RunAnalyzers=false -nologo -clp:'ErrorsOnly;NoSummary'
    if ($LASTEXITCODE) {
        # One C# error makes the XAML compiler report every type of the app as unknown.
        $code = $errors -match 'error CS'
        ($code ? $code : $errors) | Select-Object -Unique -First 20
        exit 1
    }
}

$exe = [IO.Path]::GetFullPath("$root/src/BetterClipboard.App/bin/x64/Debug/net10.0-windows10.0.26100.0/win-x64/BetterClipboard.exe")
$known = [regex]::Matches([IO.File]::ReadAllText("$PSScriptRoot/ui/Scenarios.cs"), '\["([\w-]+)"\] = ') | ForEach-Object { $_.Groups[1].Value }
$names = @($Scenario ? ($Scenario -split ',') : $known)
if ($unknown = $names | Where-Object { $_ -notin $known }) { throw "Unknown scenario: $unknown. Known: $known" }
New-Item -ItemType Directory -Force $Out | Out-Null

# The pictures of Settings show this path: under the same name each time, they stay the same.
$scratch = 'bc-ui', "bc-ui-$PID" | ForEach-Object { Join-Path ([IO.Path]::GetTempPath()) $_ } | Where-Object { -not (Test-Path $_) } | Select-Object -First 1

# A few programs share the scenarios, as starting one costs more than most scenarios do.
$clock = [Diagnostics.Stopwatch]::StartNew()
Add-Type -Path "$PSScriptRoot/unseen.cs"
$running = 1..[Math]::Min($Processes, $names.Count) | ForEach-Object {
    [UnseenDesktop]::Start($exe, '--background', @{ BETTERCLIPBOARD_DATA_DIR = "$scratch/$_"; BETTERCLIPBOARD_HEADLESS = $names -join ','; BETTERCLIPBOARD_HEADLESS_LAST = $Out })
}
$running.WaitForExit()

$failed = 0
$changed = foreach ($name in $names) {
    $folder = "$scratch/$name"
    $log = @(Get-Content "$folder/log.txt" -ErrorAction Ignore)
    $seconds = Get-Content "$folder/done.txt" -ErrorAction Ignore
    $ok = $seconds -and -not ($log -match '^FAIL')
    if (-not $ok) { $failed++ }
    Write-Host "$($ok ? 'ok  ' : 'FAIL') $name $($seconds ? "($seconds s)" : '(did not finish)')"
    $log | ForEach-Object { Write-Host "     $_" }
    if (-not $ok) {
        Get-ChildItem $folder -Recurse -Filter *.log -ErrorAction Ignore | Get-Content -Tail 25 | Where-Object { $_ -match '\[(WRN|ERR)\]|xception' } | ForEach-Object { Write-Host "     $_" }
    }
    Copy-Item "$folder/*.png" $Out
    Get-Content "$folder/changed.txt" -ErrorAction Ignore
}
Remove-Item -Recurse -Force $scratch -ErrorAction Ignore
"$($names.Count) scenario(s), $failed failed, $([int]$clock.Elapsed.TotalSeconds) s; pictures in $Out; new or different: $($changed ? $changed -join ', ' : 'none')"
exit [Math]::Min($failed, 1)
