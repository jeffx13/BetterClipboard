using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Content;

public static class CaptureTrim
{
    public static ClipCapture? TrimPlainText(ClipCapture capture)
    {
        if (capture.Origin is not (ClipOrigin.Captured or ClipOrigin.WindowsHistory or ClipOrigin.WindowsPinned)
            || capture.Formats.Any(f => f.Name == ClipFormatNames.HDrop))
        {
            return null;
        }

        var formats = capture.Formats.ToArray();
        int index = Array.FindIndex(formats, f => f.Name == ClipFormatNames.UnicodeText);
        if (index < 0)
        {
            return null;
        }

        string text = UnicodeTextCodec.Decode(formats[index].Data);
        string trimmed = TextTrim.TrimEnds(text);
        if (ReferenceEquals(trimmed, text))
        {
            return null;
        }

        formats[index] = new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(trimmed));
        return capture.WithFormats(formats);
    }

    public static bool WritesBack(ClipCapture capture) =>
        capture is { Origin: ClipOrigin.Captured, PlainTextOnly: true, Formats.Count: 1, ClipboardSequence: not null };
}
