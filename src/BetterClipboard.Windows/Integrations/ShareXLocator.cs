using System.Diagnostics;
using System.Text.Json;
using BetterClipboard.Core.Integrations;
using BetterClipboard.Core.Model;
using Microsoft.Win32;

namespace BetterClipboard.Windows.Integrations;

/// <param name="ExecutablePath">Null when only its folder was found.</param>
public sealed record ShareXInstallation(bool IsInstalled, string? ExecutablePath, string PersonalFolder, IReadOnlyList<ShareXFolderRule> Folders, string ThumbnailSuffix) : IScreenshotFolders
{
    public const string DefaultThumbnailSuffix = "-thumbnail";

    public static ShareXInstallation NotFound { get; } = new(false, null, string.Empty, [], DefaultThumbnailSuffix);

    public bool IsPresent => IsInstalled;

    public IReadOnlyList<string> WatchFolders => ShareXFolderRule.MinimalRoots(Folders);

    public bool IncludeSubfolders => true;

    public ClipOrigin Origin => ClipOrigin.ShareX;

    public bool IsScreenshotFile(string path) =>
        WindowsScreenshots.IsImageFile(path)
        && !(ThumbnailSuffix.Length > 0 && Path.GetFileNameWithoutExtension(path).EndsWith(ThumbnailSuffix, StringComparison.OrdinalIgnoreCase))
        && Folders.Any(rule => rule.Contains(path));

    public SourceAppInfo SourceOf(string path) => new("ShareX", ExecutablePath, "ShareX");
}

/// <summary>Handed in, so that tests can use folders of their own.</summary>
public sealed record ShareXLocatorInputs(
    string? InstallDirectory,
    string? RegistryPersonalPath,
    string DocumentsFolder,
    string LocalAppDataFolder);

/// <summary>
/// Finds ShareX's screenshot folders by its own rules: next to the program for the portable kind, else from the registry, else from
/// its small settings files, else in Documents. The file with its passwords is never opened.
/// </summary>
public static class ShareXLocator
{
    private const string InstallerAppId = "82E6AC09-0FEF-4390-AD9F-0DD3F5561EFC";

    /// <summary>For tests: another folder than the user's own.</summary>
    public const string PersonalFolderOverrideVariable = "BETTERCLIPBOARD_SHAREX_DIR";

    private const string DefaultSubFolderPattern = "%y-%mo";

    private const string AppName = "ShareX";
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    /// <param name="lastExecutable">Where it was found before.</param>
    public static ShareXInstallation Locate(string? lastExecutable = null)
    {
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        if (Environment.GetEnvironmentVariable(PersonalFolderOverrideVariable) is { Length: > 0 } overridden)
        {
            // The override replaces the registry lookup entirely: an isolated run must not see the real install.
            return Resolve(new ShareXLocatorInputs(null, overridden, documents, localAppData));
        }

        string? directory = FindInstallDirectory() ?? (File.Exists(lastExecutable) ? Path.GetDirectoryName(lastExecutable) : null);
        return Resolve(new ShareXLocatorInputs(directory, ReadRegistryPersonalPath(), documents, localAppData));
    }

    public static ShareXInstallation Resolve(ShareXLocatorInputs inputs)
    {
        string? exe = inputs.InstallDirectory is { } dir && File.Exists(Path.Combine(dir, "ShareX.exe")) ? Path.Combine(dir, "ShareX.exe") : null;
        string defaultPersonal = Path.Combine(inputs.DocumentsFolder, AppName);
        string personal = ResolvePersonalFolder(inputs, defaultPersonal);

        bool hasPersonalFolder = Directory.Exists(personal);
        if (inputs.InstallDirectory is null && !hasPersonalFolder)
        {
            return ShareXInstallation.NotFound;
        }

        using var config = ReadJson(Path.Combine(personal, "ApplicationConfig.json"));
        var root = config?.RootElement;

        var rules = new List<ShareXFolderRule>();
        if (Absolute(ScreenshotsParentFolder(root, personal), inputs.InstallDirectory) is { } parent)
        {
            // A missing member means ShareX's default; an explicitly empty one means "no subfolder".
            string subFolders = GetString(root, "SaveImageSubFolderPattern") ?? DefaultSubFolderPattern;
            AddRule(rules, parent, subFolders);
            if (GetString(root, "SaveImageSubFolderPatternWindow") is { Length: > 0 } windowSubFolders)
            {
                AddRule(rules, parent, windowSubFolders);
            }
        }

        if (root?.TryGetProperty("DefaultTaskSettings", out var defaults) == true)
        {
            AddOverrideFolder(defaults, inputs.InstallDirectory, rules);
        }

        string hotkeysPath = GetString(root, "CustomHotkeysConfigPath") is { Length: > 0 } custom && File.Exists(ExpandFolderVariables(custom))
            ? ExpandFolderVariables(custom)
            : Path.Combine(personal, "HotkeysConfig.json");
        using (var hotkeys = ReadJson(hotkeysPath))
        {
            if (hotkeys?.RootElement.TryGetProperty("Hotkeys", out var list) == true && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var hotkey in list.EnumerateArray())
                {
                    if (hotkey.ValueKind == JsonValueKind.Object && hotkey.TryGetProperty("TaskSettings", out var taskSettings))
                    {
                        AddOverrideFolder(taskSettings, inputs.InstallDirectory, rules);
                    }
                }
            }
        }

        string thumbnailSuffix = root?.TryGetProperty("DefaultTaskSettings", out var taskDefaults) == true
            && taskDefaults.TryGetProperty("ImageSettings", out var image)
            && GetString(image, "ThumbnailName") is { Length: > 0 } suffix
                ? suffix
                : ShareXInstallation.DefaultThumbnailSuffix;

        return new ShareXInstallation(true, exe, personal, rules.Distinct().ToArray(), thumbnailSuffix);
    }

    public static string ExpandFolderVariables(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        foreach (var folder in Enum.GetValues<Environment.SpecialFolder>())
        {
            var token = $"%{folder}%";
            if (path.Contains(token, StringComparison.OrdinalIgnoreCase))
            {
                path = path.Replace(token, Environment.GetFolderPath(folder), StringComparison.OrdinalIgnoreCase);
            }
        }

        return Environment.ExpandEnvironmentVariables(path);
    }

    /// <returns>Null when no fixed folder is left.</returns>
    public static (string Root, string Relative)? SplitPattern(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return null;
        }

        pattern = pattern.Trim();
        int token = ShareXFolderRule.FirstTokenIndex(pattern);
        string prefix = token < 0 ? pattern : pattern[..token];
        if (token >= 0)
        {
            // The token may start mid-name ("Shots-%y"): cut back to the last complete folder.
            int separator = prefix.LastIndexOfAny(['\\', '/']);
            prefix = separator < 0 ? string.Empty : prefix[..(separator + 1)];
        }

        string relative = pattern[prefix.Length..].Trim('\\', '/');
        string root = prefix.TrimEnd('\\', '/');

        // "C:" alone is drive-relative; the separator makes the check about the folder itself.
        return root.Length > 0 && Path.IsPathFullyQualified(root + Path.DirectorySeparatorChar)
            ? (Path.IsPathFullyQualified(root) ? root : root + Path.DirectorySeparatorChar, relative)
            : null;
    }

    private static string ResolvePersonalFolder(ShareXLocatorInputs inputs, string defaultPersonal)
    {
        if (inputs.InstallDirectory is { } installDirectory && File.Exists(Path.Combine(installDirectory, "Portable")))
        {
            return Path.Combine(installDirectory, AppName);
        }

        if (!string.IsNullOrWhiteSpace(inputs.RegistryPersonalPath))
        {
            return Path.GetFullPath(ExpandFolderVariables(inputs.RegistryPersonalPath.Trim()));
        }

        // PersonalPath.cfg: next to the exe wins, then the current location, then the pre-migration one.
        var candidates = new List<string>();
        if (inputs.InstallDirectory is { } exeDir)
        {
            candidates.Add(Path.Combine(exeDir, "PersonalPath.cfg"));
        }

        candidates.Add(Path.Combine(defaultPersonal, "PersonalPath.cfg"));
        candidates.Add(Path.Combine(inputs.LocalAppDataFolder, AppName, "PersonalPath.cfg"));
        foreach (var candidate in candidates)
        {
            if (ReadText(candidate) is { Length: > 0 } configured)
            {
                // Relative entries are relative to ShareX's program folder (its "absolute path" base).
                var baseDirectory = inputs.InstallDirectory ?? Path.GetDirectoryName(candidate)!;
                return Path.GetFullPath(ExpandFolderVariables(configured), baseDirectory);
            }
        }

        return defaultPersonal;
    }

    private static string ScreenshotsParentFolder(JsonElement? config, string personal)
    {
        if (GetBool(config, "UseCustomScreenshotsPath"))
        {
            string primary = GetString(config, "CustomScreenshotsPath") ?? string.Empty;
            string fallback = GetString(config, "CustomScreenshotsPath2") ?? string.Empty;
            if (primary.Length > 0)
            {
                primary = ExpandFolderVariables(primary);
                if (fallback.Length == 0 || Directory.Exists(primary))
                {
                    return primary;
                }
            }

            if (fallback.Length > 0 && Directory.Exists(ExpandFolderVariables(fallback)))
            {
                return ExpandFolderVariables(fallback);
            }
        }

        return Path.Combine(personal, "Screenshots");
    }

    private static void AddOverrideFolder(JsonElement taskSettings, string? installDirectory, List<ShareXFolderRule> rules)
    {
        if (taskSettings.ValueKind == JsonValueKind.Object
            && GetBool(taskSettings, "OverrideScreenshotsFolder")
            && GetString(taskSettings, "ScreenshotsFolder") is { Length: > 0 } pattern
            && Absolute(ExpandFolderVariables(pattern), installDirectory) is { } absolute
            && SplitPattern(absolute) is { } parts)
        {
            AddRule(rules, parts.Root, parts.Relative);
        }
    }

    private static void AddRule(List<ShareXFolderRule> rules, string root, string relativePattern)
    {
        try
        {
            rules.Add(new ShareXFolderRule(root, relativePattern));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // One unusable folder must not hide ShareX (tab) or the other folders.
        }
    }

    /// <returns>Null when it is relative and the program's folder is not known.</returns>
    private static string? Absolute(string path, string? installDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        path = path.Trim();
        if (Path.IsPathFullyQualified(path))
        {
            return path;
        }

        // Path.Combine (not GetFullPath) so name tokens such as "%y" survive untouched.
        return installDirectory is not null && !Path.IsPathRooted(path) ? Path.Combine(installDirectory, path) : null;
    }

    private static string? FindInstallDirectory()
    {
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            try
            {
                using var baseKey = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = baseKey.OpenSubKey(UninstallPath);
                if (uninstall is null)
                {
                    continue;
                }

                using (var installer = uninstall.OpenSubKey(InstallerAppId + "_is1"))
                {
                    if (installer?.GetValue("InstallLocation") is string location && Directory.Exists(location))
                    {
                        return location;
                    }
                }

                foreach (var name in uninstall.GetSubKeyNames())
                {
                    using var entry = uninstall.OpenSubKey(name);
                    if (entry?.GetValue("DisplayName") is string display && string.Equals(display, AppName, StringComparison.OrdinalIgnoreCase)
                        && entry.GetValue("InstallLocation") is string location && Directory.Exists(location))
                    {
                        return location;
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // A locked-down hive only hides one source; the others still count.
            }
        }

        try
        {
            foreach (var process in Process.GetProcessesByName(AppName))
            {
                using (process)
                {
                    if (process.MainModule?.FileName is { } exe)
                    {
                        return Path.GetDirectoryName(exe);
                    }
                }
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            // Not allowed to inspect it (elevated ShareX): fall back to the personal-folder check.
        }

        return null;
    }

    /// <returns>Null when it is not set.</returns>
    private static string? ReadRegistryPersonalPath()
    {
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            try
            {
                using var key = hive.OpenSubKey(@"SOFTWARE\ShareX");
                if (key?.GetValue("PersonalPath") is string value && value.Trim().Length > 0)
                {
                    return value;
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException or IOException)
            {
                // Unreadable: same as absent.
            }
        }

        return null;
    }

    /// <returns>Null when it cannot be read.</returns>
    private static string? ReadText(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd().Trim();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <returns>Null when it cannot be read.</returns>
    private static JsonDocument? ReadJson(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonDocument.Parse(stream, JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    private static string? GetString(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static bool GetBool(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.True;
}
