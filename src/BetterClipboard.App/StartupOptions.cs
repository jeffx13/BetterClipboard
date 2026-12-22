using BetterClipboard.Windows.Diagnostics;
using BetterClipboard.Windows.Shell;

namespace BetterClipboard.App;

/// <summary>What the command line asks for.</summary>
/// <param name="Background">Start without showing anything (sign-in, after a crash).</param>
/// <param name="Command">What a copy that runs already does.</param>
/// <param name="Crashes">The recent crashes, handed on to the next watcher (<see cref="CrashWatch"/>).</param>
public sealed record StartupOptions(bool Background, InstanceCommand Command, string? Crashes = null)
{
    private const string ShowFlyoutSwitch = "--show-flyout";
    private const string ExitSwitch = "--exit";

    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        bool Has(string flag) => args.Contains(flag, StringComparer.OrdinalIgnoreCase);
        int crashes = args.ToList().IndexOf(CrashWatch.CrashesSwitch);
        return new StartupOptions(
            Has(StartupRegistration.BackgroundSwitch),
            Has(ExitSwitch) ? InstanceCommand.Exit : Has(ShowFlyoutSwitch) ? InstanceCommand.ShowFlyout : InstanceCommand.Activate,
            crashes >= 0 ? args.ElementAtOrDefault(crashes + 1) : null);
    }
}
