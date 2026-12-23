<#
.SYNOPSIS
    Builds BetterClipboard and runs its tests: no window, and your clipboard, keys and data stay untouched.
.EXAMPLE
    pwsh dev/check.ps1
.EXAMPLE
    pwsh dev/check.ps1 search,markdown
    Only the tests whose class or method has one of these words in its name.
.EXAMPLE
    pwsh dev/check.ps1 -Full
    Also the analyzers, the translations and every screen of the app (pictures in artifacts/ui).
#>
[CmdletBinding(PositionalBinding = $false)]
param(
    # PowerShell hands "search,markdown" on as two arguments, other shells as one.
    [Parameter(ValueFromRemainingArguments)] [string[]] $Only,
    [switch] $Full
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$solution = "$root/BetterClipboard.sln"

# For all it starts, too: whoever works on this PC goes first.
[Diagnostics.Process]::GetCurrentProcess().PriorityClass = 'BelowNormal'

# The analyzers get a configuration of their own: a build without them counts as up to date for one with them.
$configuration = $Full ? 'Release' : 'Debug'
$build = $Full ? @('-warnaserror') : @('-p:RunAnalyzers=false')

# The app's markup compiler runs at every build, for 7 seconds, so a selection of tests goes without the app.
if ($Only) { $build += '-t:tests\BetterClipboard_Core_Tests;tests\BetterClipboard_Windows_Tests' }
$errors = dotnet build $solution -c $configuration @build -nologo -clp:'ErrorsOnly;NoSummary'
if ($LASTEXITCODE) {
    # One C# error makes the XAML compiler report every type of the app as unknown.
    $code = $errors -match 'error (?!WMC|XLS)'
    ($code ? $code : $errors) | Select-Object -Unique -First 20
    exit 1
}

# 8: no test of one of the two programs matches.
$filters = @($Only -split ',' | Where-Object { $_ } | ForEach-Object { '--filter-query', "/*/*/*$_*/*", '--filter-query', "/*/*/*/*$_*" })
if ($filters) { $filters += '--ignore-exit-code', '8' }
dotnet test --solution $solution -c $configuration --no-build --no-progress @filters
$failed = $LASTEXITCODE

if ($Full) {
    python "$PSScriptRoot/catalog.py" check
    $failed += $LASTEXITCODE
    & "$PSScriptRoot/ui.ps1"
    $failed += $LASTEXITCODE
}
exit [Math]::Min($failed, 1)
