using Microsoft.Win32;

namespace BetterClipboard.Windows.Shell;

/// <summary>"Start with Windows": this user's Run entry.</summary>
public static class StartupRegistration
{
    public const string BackgroundSwitch = "--background";

    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Where Settings &gt; Apps &gt; Startup and Task Manager note that the user switched an entry off.</summary>
    private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private const string ValueName = "BetterClipboard";

    public static bool IsEnabled(string executablePath) => IsEnabled(executablePath, Registry.CurrentUser);

    public static void SetEnabled(bool enabled, string executablePath) => SetEnabled(enabled, executablePath, Registry.CurrentUser);

    internal static bool IsEnabled(string executablePath, RegistryKey user)
    {
        using var run = user.OpenSubKey(RunKey);
        using var approved = user.OpenSubKey(ApprovedKey);
        bool switchedOff = approved?.GetValue(ValueName) is byte[] { Length: > 0 } mark && (mark[0] & 1) == 1;
        return !switchedOff && run?.GetValue(ValueName) is string command && command.Contains(executablePath, StringComparison.OrdinalIgnoreCase);
    }

    internal static void SetEnabled(bool enabled, string executablePath, RegistryKey user)
    {
        using var run = user.CreateSubKey(RunKey, writable: true);
        if (!enabled)
        {
            run.DeleteValue(ValueName, throwOnMissingValue: false);
            return;
        }

        run.SetValue(ValueName, $"\"{executablePath}\" {BackgroundSwitch}", RegistryValueKind.String);
        using var approved = user.OpenSubKey(ApprovedKey, writable: true);
        approved?.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
