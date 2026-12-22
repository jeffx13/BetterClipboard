using BetterClipboard.Core.Content;
using BetterClipboard.Core.Documents;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.NotepadPlusPlus;

public static class NotepadPlusPlusSources
{
    public const string ProcessName = "notepad++";

    public const string ExecutableName = "notepad++.exe";

    /// <summary>The name Windows reports for Notepad++ too, so its tab also lists what was copied there.</summary>
    public const string DisplayName = "Notepad++";

    public const string DocumentScope = "notepad++";

    /// <summary>The name "Ignored apps" compares, so ignoring Notepad++ also keeps its tabs and files out.</summary>
    public static SourceAppInfo Source(string? executablePath) => new(ProcessName, executablePath, DisplayName);

    /// <summary>The text exactly as the tab has it, so that it merges with a copy of the whole tab.</summary>
    public static ClipCapture TabCapture(string text, string? tabName, DateTimeOffset writtenUtc, string? executablePath)
    {
        return new ClipCapture
        {
            Formats = [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(text))],
            CapturedAtUtc = writtenUtc,
            Source = Source(executablePath),
            SourceTitle = tabName,
            Origin = ClipOrigin.NotepadPlusPlusTab,
        };
    }

    /// <summary>Opened again it is the same text, so the one entry moves to the top.</summary>
    public static ClipCapture FileCapture(string path, DateTimeOffset openedUtc, string? executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return new ClipCapture
        {
            Formats = [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(path))],
            CapturedAtUtc = openedUtc,
            Source = Source(executablePath),
            Origin = ClipOrigin.NotepadPlusPlusFile,
        };
    }
}
