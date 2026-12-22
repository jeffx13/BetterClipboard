using System.Text;
using System.Text.RegularExpressions;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Integrations;

public enum ScreenshotTool
{
    SnippingTool,

    WinPrtScn,

    Other,
}

/// <summary>
/// The files Windows' own screenshot tools save. Their names begin with a translated word, so only the shape counts: a date and
/// time from Snipping Tool, a number in brackets from Win+PrtScn. A file copied into the folder keeps its old time and is no new
/// screenshot.
/// </summary>
public static partial class WindowsScreenshots
{
    public const string SnippingToolName = "Snipping Tool";

    public const string WinPrtScnName = "Win+PrtScn";

    public const string SnippingToolExecutableName = "SnippingTool.exe";

    public static readonly TimeSpan FreshWriteWindow = TimeSpan.FromMinutes(2);

    /// <summary>Without a process: it is part of Explorer.</summary>
    public static readonly SourceAppInfo WinPrtScnSource = new(WinPrtScnName, null, WinPrtScnName);

    public const string FolderSourceName = "Screenshots folder";

    public static readonly SourceAppInfo FolderSource = new("Screenshots", null, FolderSourceName);

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".jxr", ".webp", ".tif", ".tiff", ".heic", ".heif",
    };

    private static ReadOnlySpan<byte> PngEnd => [0, 0, 0, 0, (byte)'I', (byte)'E', (byte)'N', (byte)'D', 0xAE, 0x42, 0x60, 0x82];

    /// <summary>The name its copies carry too, so one entry in the ignored apps keeps both out.</summary>
    public static SourceAppInfo SnippingToolSource(string? executablePath) => new("SnippingTool", executablePath, SnippingToolName);

    public static bool IsImageFile(string fileName) => ImageExtensions.Contains(Path.GetExtension(fileName));

    public static ScreenshotTool Classify(string fileName)
    {
        var name = Path.GetFileName(fileName);
        return SnippingToolFileName().IsMatch(name) ? ScreenshotTool.SnippingTool
            : WinPrtScnFileName().IsMatch(name) ? ScreenshotTool.WinPrtScn
            : ScreenshotTool.Other;
    }

    public static SourceAppInfo SourceFor(ScreenshotTool tool, string? snippingToolPath) => tool switch
    {
        ScreenshotTool.SnippingTool => SnippingToolSource(snippingToolPath),
        ScreenshotTool.WinPrtScn => WinPrtScnSource,
        _ => FolderSource,
    };

    public static bool IsFresh(DateTimeOffset writtenUtc, DateTimeOffset nowUtc) => nowUtc - writtenUtc <= FreshWriteWindow;

    /// <summary>
    /// From the bytes alone, so that the writing program is never locked out: PNG, JPEG and GIF have an end mark, BMP says its
    /// length.
    /// </summary>
    /// <returns>Null when the format is another one.</returns>
    public static bool? LooksComplete(ReadOnlySpan<byte> bytes, string fileName)
    {
        if (bytes.Length >= 8 && bytes[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return bytes.EndsWith(PngEnd);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xD8)
        {
            // Rarely something follows the end mark; then the caller waits until its time is up.
            return bytes.Length >= 4 && bytes[^2] == 0xFF && bytes[^1] == 0xD9;
        }

        if (bytes.Length >= 6 && bytes[0] == (byte)'G' && bytes[1] == (byte)'I' && bytes[2] == (byte)'F')
        {
            return bytes[^1] == 0x3B;
        }

        if (bytes.Length >= 14 && bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
        {
            uint declared = BitConverter.ToUInt32(bytes[2..6]);
            return declared > 14 && bytes.Length >= declared;
        }

        // An empty or short file of a format with a signature is still being written; other formats cannot tell.
        var extension = Path.GetExtension(fileName);
        return extension.Equals(".png", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".gif", StringComparison.OrdinalIgnoreCase)
            || extension.Equals(".bmp", StringComparison.OrdinalIgnoreCase)
            ? false
            : null;
    }

    /// <summary>What Snipping Tool's own switch says: one byte, then the time it was set. Never touched means on.</summary>
    public static bool SavesFiles(uint type, byte[] autoSaveScreenshots) =>
        type != 0x5F5E10B || autoSaveScreenshots.Length < 9 || autoSaveScreenshots[0] != 0;

    [GeneratedRegex(@"^.+? \d{4}-\d{2}-\d{2} \d{6}(?: ?\(\d+\))?\.png$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SnippingToolFileName();

    [GeneratedRegex(@"^.+? ?\(\d+\)\.png$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WinPrtScnFileName();
}
