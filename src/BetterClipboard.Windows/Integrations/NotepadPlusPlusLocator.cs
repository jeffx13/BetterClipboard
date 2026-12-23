using BetterClipboard.Core.NotepadPlusPlus;
using Microsoft.Win32;

namespace BetterClipboard.Windows.Integrations;

/// <param name="ExecutablePath">Null when there is none.</param>
/// <param name="DataFolders">Where its session files are.</param>
public sealed record NotepadPlusPlusLocation(string? ExecutablePath, IReadOnlyList<string> DataFolders, bool KeepsUnsavedTabs)
{
    public static NotepadPlusPlusLocation None { get; } = new(null, [], KeepsUnsavedTabs: true);

    public bool IsInstalled => ExecutablePath is not null || DataFolders.Count > 0;
}

/// <summary>
/// Finds Notepad++ and its settings folder by its own rules: the folder given when it was started, else its own one for the
/// portable kind (not in Program Files, where it ignores that), else the one in AppData.
/// </summary>
public static class NotepadPlusPlusLocator
{
    /// <summary>For tests: the only folder that is then looked at.</summary>
    private const string OverrideVariable = "BETTERCLIPBOARD_NOTEPADPP_DIR";

    /// <param name="lastExecutable">Where it was found before.</param>
    public static NotepadPlusPlusLocation Locate(string? lastExecutable = null)
    {
        try
        {
            var overrideFolder = Environment.GetEnvironmentVariable(OverrideVariable);
            if (!string.IsNullOrWhiteSpace(overrideFolder))
            {
                return Build(null, [Path.GetFullPath(overrideFolder)]);
            }

            var folders = new List<string>();
            string? executable = null;
            foreach (var (path, commandLine) in RunningCopies())
            {
                executable ??= path;
                AddOnce(folders, SettingsFolderOf(path, commandLine));
            }

            if (executable is null && (InstalledExecutable() ?? (File.Exists(lastExecutable) ? lastExecutable : null)) is { } closed)
            {
                executable = closed;
                AddOnce(folders, SettingsFolderOf(closed, null));
            }

            var appData = AppDataFolder();
            if (appData is not null && File.Exists(Path.Combine(appData, "session.xml")))
            {
                AddOnce(folders, appData);
            }

            return Build(executable, folders.Where(Directory.Exists).ToList());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException or InvalidOperationException)
        {
            return NotepadPlusPlusLocation.None;
        }
    }

    internal static string SettingsFolderOf(string executablePath, string? commandLine)
    {
        if (SettingsDirArgument(commandLine) is { } fromCommandLine)
        {
            return fromCommandLine;
        }

        var folder = Path.GetDirectoryName(executablePath);
        if (folder is not null && File.Exists(Path.Combine(folder, "doLocalConf.xml")) && !IsDirectlyInProgramFiles(folder))
        {
            return folder;
        }

        return AppDataFolder() ?? folder ?? string.Empty;
    }

    internal static string? SettingsDirArgument(string? commandLine)
    {
        const string Flag = "-settingsDir=";
        if (string.IsNullOrEmpty(commandLine))
        {
            return null;
        }

        int at = commandLine.IndexOf(Flag, StringComparison.Ordinal);
        if (at < 0)
        {
            return null;
        }

        var rest = commandLine[(at + Flag.Length)..];
        string value;
        if (rest.StartsWith('"'))
        {
            // A quoted folder may contain spaces; an unterminated quote takes the rest of the line.
            int end = rest.IndexOf('"', 1);
            value = end > 0 ? rest[1..end] : rest[1..];
        }
        else
        {
            value = rest.Split([' ', '\t'], 2)[0];
        }

        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    private static NotepadPlusPlusLocation Build(string? executable, IReadOnlyList<string> folders)
    {
        bool keepsTabs = true;
        try
        {
            if (folders.Count > 0)
            {
                using var stream = new FileStream(Path.Combine(folders[0], "config.xml"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                keepsTabs = NotepadPlusPlusFiles.KeepsUnsavedTabs(stream);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
        {
            // Notepad++ writes the file when it is closed for the first time.
        }

        return new NotepadPlusPlusLocation(executable, folders, keepsTabs);
    }

    private static IEnumerable<(string Path, string? CommandLine)> RunningCopies()
    {
        foreach (var (_, processId) in NotepadPlusPlusClient.FindWindows())
        {
            var path = Clipboard.SourceAppResolver.TryGetImagePath(processId);
            if (path is null || !string.Equals(Path.GetFileName(path), NotepadPlusPlusSources.ExecutableName, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            yield return (path, CommandLineOf(processId));
        }
    }

    /// <summary>Null when it cannot be read.</summary>
    private static string? CommandLineOf(uint processId)
    {
        nint handle = Interop.NativeMethods.OpenProcess(Interop.NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (handle == 0)
        {
            return null;
        }

        try
        {
            return NotepadPlusPlusClient.CommandLineOf(handle);
        }
        finally
        {
            Interop.NativeMethods.CloseHandle(handle);
        }
    }

    /// <returns>Null when it is not installed.</returns>
    private static string? InstalledExecutable()
    {
        foreach (var view in (ReadOnlySpan<RegistryView>)[RegistryView.Registry64, RegistryView.Registry32])
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var key = root.OpenSubKey(@"SOFTWARE\Notepad++");
            if (key?.GetValue(null) is string folder && !string.IsNullOrWhiteSpace(folder))
            {
                var exe = Path.Combine(folder.Trim(), NotepadPlusPlusSources.ExecutableName);
                if (File.Exists(exe))
                {
                    return exe;
                }
            }
        }

        return null;
    }

    private static string? AppDataFolder()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return string.IsNullOrEmpty(appData) ? null : Path.Combine(appData, "Notepad++");
    }

    /// <summary>There Notepad++ ignores that it is a portable one.</summary>
    private static bool IsDirectlyInProgramFiles(string folder)
    {
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(folder));
        return parent is not null && new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        }.Any(p => !string.IsNullOrEmpty(p) && string.Equals(Path.TrimEndingDirectorySeparator(p), parent, StringComparison.OrdinalIgnoreCase));
    }

    private static void AddOnce(List<string> folders, string folder)
    {
        if (!string.IsNullOrWhiteSpace(folder) && !folders.Contains(folder, StringComparer.OrdinalIgnoreCase))
        {
            folders.Add(folder);
        }
    }
}
