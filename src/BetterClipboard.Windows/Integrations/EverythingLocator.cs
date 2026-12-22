using BetterClipboard.Core.Diagnostics;
using Microsoft.Win32;

namespace BetterClipboard.Windows.Integrations;

/// <summary>
/// Finds an Everything that is installed but not running. In tests the registry is not read, so that the user's own stays out of
/// them.
/// </summary>
public static class EverythingLocator
{
    /// <returns>Its program; null when there is none.</returns>
    public static string? Locate()
    {
        if (EverythingClient.IsInstanceOverridden)
        {
            return null;
        }

        try
        {
            return Find(UninstallEntries(), path => SignedProgram.Everything.CheckFile(path).IsTrusted);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warn($"Looking for Everything failed: {ex.Message}");
            return null;
        }
    }

    internal static string? Find(IEnumerable<UninstallEntry> entries, Func<string, bool> isTrusted) =>
        entries.Where(entry => entry.DisplayName?.StartsWith("Everything", StringComparison.OrdinalIgnoreCase) == true)
            .SelectMany(Candidates)
            .FirstOrDefault(isTrusted);

    private static IEnumerable<string> Candidates(UninstallEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.InstallLocation))
        {
            yield return Path.Combine(Unquoted(entry.InstallLocation), "Everything.exe");
        }

        if (!string.IsNullOrWhiteSpace(entry.DisplayIcon))
        {
            // Without the number of the icon at its end, and only then without the quotes around it.
            string icon = entry.DisplayIcon;
            int comma = icon.LastIndexOf(',');
            yield return Unquoted(comma > 0 && int.TryParse(icon.AsSpan(comma + 1), out _) ? icon[..comma] : icon);
        }

        if (!string.IsNullOrWhiteSpace(entry.UninstallString))
        {
            string command = entry.UninstallString.Trim();
            string program = command.StartsWith('"') ? command.Split('"')[1] : command.Split(' ')[0];
            yield return Path.Combine(Path.GetDirectoryName(program) ?? string.Empty, "Everything.exe");
        }
    }

    private static string Unquoted(string value) => value.Trim().Trim('"').Trim();

    private static IEnumerable<UninstallEntry> UninstallEntries()
    {
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Registry64) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var uninstall = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
            foreach (string name in uninstall?.GetSubKeyNames() ?? [])
            {
                using var key = uninstall!.OpenSubKey(name);
                yield return new(
                    key?.GetValue("DisplayName") as string,
                    key?.GetValue("InstallLocation") as string,
                    key?.GetValue("DisplayIcon") as string,
                    key?.GetValue("UninstallString") as string);
            }
        }
    }

    internal sealed record UninstallEntry(string? DisplayName, string? InstallLocation, string? DisplayIcon, string? UninstallString);
}
