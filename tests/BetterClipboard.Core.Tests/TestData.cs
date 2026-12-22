using System.Text;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Tests;

internal static class TestData
{
    public static readonly DateTimeOffset Now = new(2026, 9, 25, 12, 0, 0, TimeSpan.Zero);

    public static readonly SourceAppInfo Notepad = new("Notepad", @"C:\Windows\notepad.exe", "Notepad");

    public static ClipCapture Text(string text, DateTimeOffset? at = null, ClipOrigin origin = ClipOrigin.Captured, bool pin = false, SourceAppInfo? source = null) => new()
    {
        Formats = [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(text))],
        CapturedAtUtc = at ?? Now,
        Origin = origin,
        Pin = pin,
        Source = source ?? Notepad,
    };

    public static ClipCapture Rich(string text, string html) => new()
    {
        Formats =
        [
            new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(text)),
            new ClipFormatData(ClipFormatNames.Html, Encoding.UTF8.GetBytes(html)),
        ],
        CapturedAtUtc = Now,
        Source = Notepad,
    };

    public static ClipCapture Files(params string[] paths) => new()
    {
        Formats = [new ClipFormatData(ClipFormatNames.HDrop, DropFilesCodec.Encode(paths))],
        CapturedAtUtc = Now,
        Source = Notepad,
    };

    public static ClipCapture Image(byte seed, int size = 64) => new()
    {
        Formats = [new ClipFormatData(ClipFormatNames.Png, Enumerable.Repeat(seed, size).ToArray())],
        CapturedAtUtc = Now,
        Source = Notepad,
    };

    public static readonly SourceAppInfo ShareX = new("ShareX", @"C:\Program Files\ShareX\ShareX.exe", "ShareX");

    public static ClipCapture ShareXShot(byte seed, DateTimeOffset? at = null) => new()
    {
        Formats = [new ClipFormatData(ClipFormatNames.Png, Enumerable.Repeat(seed, 64).ToArray())],
        CapturedAtUtc = at ?? Now,
        Origin = ClipOrigin.ShareX,
        Source = ShareX,
    };

    public static TempDirectory NewTempDirectory() => new();
}
