using Microsoft.Win32;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Shell;

/// <summary>
/// Puts a folder on the user's PATH or takes it off, so that terminals find <c>bclip</c>. Variables stay unexpanded, as the user
/// wrote them. Not on the UI thread: telling the other windows takes up to two seconds for each slow one.
/// </summary>
public static class UserPath
{
    private const string EnvironmentKey = "Environment";
    private const string ValueName = "Path";

    public static bool Contains(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        return Entries(Read()).Any(entry => SamePath(entry, directory));
    }

    public static bool Add(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!TryAppend(Read(), directory, out var updated))
        {
            return false;
        }

        Write(updated);
        return true;
    }

    public static bool Remove(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!TryRemove(Read(), directory, out var updated))
        {
            return false;
        }

        Write(updated);
        return true;
    }

    /// <summary>Every other entry stays as it is; variables are only expanded for comparing.</summary>
    internal static bool TryAppend(string value, string directory, out string updated)
    {
        var entries = Entries(value).ToList();
        if (entries.Any(entry => SamePath(entry, directory)))
        {
            updated = value;
            return false;
        }

        entries.Add(Path.TrimEndingDirectorySeparator(directory));
        updated = string.Join(';', entries);
        return true;
    }

    internal static bool TryRemove(string value, string directory, out string updated)
    {
        var entries = Entries(value).ToList();
        if (entries.RemoveAll(entry => SamePath(entry, directory)) == 0)
        {
            updated = value;
            return false;
        }

        updated = string.Join(';', entries);
        return true;
    }

    private static string Read()
    {
        using var key = Registry.CurrentUser.OpenSubKey(EnvironmentKey);
        return key?.GetValue(ValueName, string.Empty, RegistryValueOptions.DoNotExpandEnvironmentNames) as string ?? string.Empty;
    }

    private static void Write(string value)
    {
        using (var key = Registry.CurrentUser.CreateSubKey(EnvironmentKey, writable: true))
        {
            key.SetValue(ValueName, value, RegistryValueKind.ExpandString);
        }

        // Best effort: a hung window must not block us (SMTO_ABORTIFHUNG, 2 s each).
        SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, 0, EnvironmentKey, SMTO_ABORTIFHUNG, 2000, out _);
    }

    private static IEnumerable<string> Entries(string value) =>
        value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static bool SamePath(string entry, string directory) =>
        string.Equals(
            Path.TrimEndingDirectorySeparator(Environment.ExpandEnvironmentVariables(entry)),
            Path.TrimEndingDirectorySeparator(directory),
            StringComparison.OrdinalIgnoreCase);
}
