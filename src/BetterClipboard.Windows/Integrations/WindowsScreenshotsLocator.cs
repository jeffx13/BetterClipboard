using System.Runtime.InteropServices;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Integrations;
using BetterClipboard.Core.Model;
using BetterClipboard.Windows.Interop;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace BetterClipboard.Windows.Integrations;

/// <param name="Folder">Null when Windows cannot tell.</param>
public sealed record WindowsScreenshotsLocation(string? Folder, string? SnippingToolPath, bool SnippingToolSavesFiles = true) : IScreenshotFolders
{
    public bool IsPresent => Folder is not null;

    public IReadOnlyList<string> WatchFolders => Folder is null ? [] : [Folder];

    public bool IncludeSubfolders => false;

    public ClipOrigin Origin => ClipOrigin.WindowsScreenshot;

    public bool IsScreenshotFile(string path) => WindowsScreenshots.IsImageFile(path);

    public SourceAppInfo SourceOf(string path) => WindowsScreenshots.SourceFor(WindowsScreenshots.Classify(path), SnippingToolPath);
}

public static class WindowsScreenshotsLocator
{
    /// <summary>For tests: another folder than the user's own.</summary>
    public const string FolderOverrideVariable = "BETTERCLIPBOARD_SCREENSHOTS_DIR";

    private static readonly Guid ScreenshotsFolderId = new("b7bede81-df94-4682-a7d8-57a52620b86f");

    private const string PackagesKeyPath = @"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages";

    private const string SnippingToolFamilyName = "Microsoft.ScreenSketch_8wekyb3d8bbwe";

    private static readonly Lock SettingsGate = new();

    private static (long Length, DateTime WrittenUtc, bool SavesFiles) lastSettings = (0, default, true);

    /// <summary>Never throws.</summary>
    public static WindowsScreenshotsLocation Locate()
    {
        var snippingTool = FindSnippingTool();
        return new WindowsScreenshotsLocation(ResolveFolder(), snippingTool, snippingTool is null || SnippingToolSavesFiles());
    }

    /// <returns>Null when Windows cannot tell.</returns>
    public static string? ResolveFolder()
    {
        var overridden = Environment.GetEnvironmentVariable(FolderOverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            return Path.GetFullPath(overridden.Trim());
        }

        int hr = NativeMethods.SHGetKnownFolderPath(in ScreenshotsFolderId, NativeMethods.KF_FLAG_DONT_VERIFY, 0, out var pointer);
        try
        {
            return hr == 0 ? Marshal.PtrToStringUni(pointer) : null;
        }
        finally
        {
            // Allocated by the shell even on some failures; freeing NULL is a no-op.
            Marshal.FreeCoTaskMem(pointer);
        }
    }

    public static string? FindSnippingTool()
    {
        try
        {
            using var packages = Registry.CurrentUser.OpenSubKey(PackagesKeyPath);

            // The newest one: during an update there are two.
            var newest = (packages?.GetSubKeyNames() ?? [])
                .Where(name => name.StartsWith("Microsoft.ScreenSketch_", StringComparison.OrdinalIgnoreCase) && name.EndsWith("__8wekyb3d8bbwe", StringComparison.OrdinalIgnoreCase))
                .Select(name => (Name: name, Version: Version.TryParse(name.Split('_')[1], out var parsed) ? parsed : null))
                .Where(candidate => candidate.Version is not null)
                .OrderByDescending(candidate => candidate.Version)
                .FirstOrDefault();
            if (newest.Name is not { } fullName || packages is null)
            {
                return null;
            }

            using var package = packages.OpenSubKey(fullName);
            if (package?.GetValue("PackageRootFolder") is not string root)
            {
                return null;
            }

            var exe = Path.Combine(root, "SnippingTool", WindowsScreenshots.SnippingToolExecutableName);
            return File.Exists(exe) ? exe : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return null;
        }
    }

    /// <summary>A running Snipping Tool may hold its settings; then the last answer counts.</summary>
    public static bool SnippingToolSavesFiles()
    {
        var file = new FileInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", SnippingToolFamilyName, "Settings", "settings.dat"));
        lock (SettingsGate)
        {
            if (file.Exists && (lastSettings.Length, lastSettings.WrittenUtc) != (file.Length, file.LastWriteTimeUtc) && ReadCopy(file) is { } saves)
            {
                lastSettings = (file.Length, file.LastWriteTimeUtc, saves);
            }

            return lastSettings.SavesFiles;
        }
    }

    /// <returns>Null when it cannot be read.</returns>
    private static bool? ReadCopy(FileInfo settings)
    {
        DirectoryInfo? scratch = null;
        try
        {
            scratch = Directory.CreateTempSubdirectory("BetterClipboard-snipping-");
            foreach (var file in settings.Directory!.GetFiles("settings.dat*"))
            {
                File.Copy(file.FullName, Path.Combine(scratch.FullName, file.Name));
            }

            int rc = NativeMethods.RegLoadAppKey(Path.Combine(scratch.FullName, "settings.dat"), out var root, NativeMethods.KEY_READ, 0, 0);
            using (root)
            {
                if (rc != 0)
                {
                    AppLog.Info($"Snipping Tool's settings could not be read ({rc}).");
                    return null;
                }

                using var rootKey = RegistryKey.FromHandle(root);
                using var localState = rootKey.OpenSubKey("LocalState");
                return localState is null || ReadRaw(localState.Handle, "AutoSaveScreenshots") is not { } value || WindowsScreenshots.SavesFiles(value.Type, value.Data);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            DeleteScratch(scratch);
        }
    }

    /// <returns>Null when it is missing or far too large for a setting.</returns>
    private static unsafe (uint Type, byte[] Data)? ReadRaw(SafeRegistryHandle key, string name)
    {
        var buffer = new byte[64 * 1024];
        uint size = (uint)buffer.Length;
        int rc;
        uint type;
        fixed (byte* data = buffer)
        {
            rc = NativeMethods.RegQueryValueEx(key, name, 0, out type, data, ref size);
        }

        return rc == 0 ? (type, buffer[..(int)size]) : null;
    }

    /// <summary>Windows lets go of the file a moment after it was closed.</summary>
    private static void DeleteScratch(DirectoryInfo? scratch)
    {
        for (int attempt = 0; scratch is not null && attempt < 10; attempt++)
        {
            try
            {
                scratch.Delete(recursive: true);
                return;
            }
            catch (DirectoryNotFoundException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Thread.Sleep(50);
            }
        }
    }
}
