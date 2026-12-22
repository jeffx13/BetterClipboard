<#
.SYNOPSIS
    Runs the app's screens unseen and saves pictures of them: no visible window, no focus, clipboard, key or tray icon of yours.
.EXAMPLE
    pwsh -NoProfile -File dev/ui.ps1 panel,settings
    Builds the app, runs both scenarios (dev/ui/Scenarios.cs) side by side and leaves their pictures in artifacts/ui.
.EXAMPLE
    pwsh -NoProfile -File dev/ui.ps1 -NoBuild -Out artifacts/ui-before
    Runs every scenario on the last build.
#>
[CmdletBinding()]
param(
    [string[]] $Scenario,
    [string] $Out = 'artifacts/ui',
    [switch] $NoBuild,
    [int] $TimeoutSeconds = 60
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$Out = [IO.Path]::GetFullPath($Out, $root)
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

$exe = "$root/src/BetterClipboard.App/bin/x64/Debug/net10.0-windows10.0.26100.0/win-x64/BetterClipboard.exe"
$known = [regex]::Matches([IO.File]::ReadAllText("$PSScriptRoot/ui/Scenarios.cs"), '\["([\w-]+)"\] = ') | ForEach-Object { $_.Groups[1].Value }
$names = @($Scenario ? ($Scenario -split ',') : $known)
if ($unknown = $names | Where-Object { $_ -notin $known }) { throw "Unknown scenario: $unknown. Known: $known" }
New-Item -ItemType Directory -Force $Out | Out-Null
$scratch = Join-Path ([IO.Path]::GetTempPath()) "bc-ui-$PID"

$clock = [Diagnostics.Stopwatch]::StartNew()
$failed = 0
# More at once make the PC so busy that they only wait for each other.
$names | ForEach-Object -ThrottleLimit 12 -Parallel {
    $start = [Diagnostics.ProcessStartInfo]::new($using:exe, '--background')
    $start.UseShellExecute = $false
    $start.Environment['BETTERCLIPBOARD_DATA_DIR'] = $data = New-Item -ItemType Directory -Force "$using:scratch/$_"
    $start.Environment['BETTERCLIPBOARD_HEADLESS'] = $_
    $process = [Diagnostics.Process]::Start($start)
    $ended = $process.WaitForExit($using:TimeoutSeconds * 1000)
    if (-not $ended) { $process.Kill($true); $process.WaitForExit() }
    [pscustomobject]@{ Name = $_; Data = $data; Ended = $ended; Code = $process.ExitCode; Seconds = ($process.ExitTime - $process.StartTime).TotalSeconds }
} | ForEach-Object {
    $ok = $_.Ended -and $_.Code -eq 0
    '{0,-4} {1} ({2:n1} s)' -f ($ok ? 'ok' : 'FAIL'), $_.Name, $_.Seconds
    if (Test-Path "$($_.Data)/out") {
        Copy-Item "$($_.Data)/out/*.png" $Out
        Get-Content "$($_.Data)/out/log.txt" -ErrorAction Ignore | ForEach-Object { "     $_" }
    }
    if (-not $ok) {
        $failed++
        if ($_.Ended) { "     exit code $($_.Code)" } else { "     still running after $TimeoutSeconds s; stopped" }
        Get-ChildItem $_.Data -Recurse -Filter *.log | Get-Content -Tail 25 | Where-Object { $_ -match '\[(WRN|ERR)\]|xception' } | ForEach-Object { "     $_" }
    }
}
Remove-Item -Recurse -Force $scratch -ErrorAction Ignore
"$($names.Count) scenario(s), $failed failed, $([int]$clock.Elapsed.TotalSeconds) s; pictures in $Out"
exit [Math]::Min($failed, 1)
