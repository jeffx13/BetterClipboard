using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Presentation;

/// <summary>Only as much of a preview as the item's lines can show.</summary>
public static class CardPreview
{
    public const int MaxCharsPerLine = 500;

    /// <summary>So much of the line is shown before a hit far to its right.</summary>
    private const int CharsBeforeHit = 30;

    /// <summary>A text that goes on ends with "…": the text block adds one only where it cuts a line.</summary>
    public static string For(string preview, int lines)
    {
        int kept = Math.Clamp(lines, 1, AppSettings.MaxLinesPerCard);

        // A preview's lines end with "\n" alone.
        int end = -1;
        for (int line = 0; line < kept && (line == 0 || end >= 0); line++)
        {
            end = preview.IndexOf('\n', end + 1);
        }

        int maxChars = (kept + 1) * MaxCharsPerLine;
        if (end >= 0 && end <= maxChars)
        {
            return preview.AsSpan(end).IsWhiteSpace() ? preview[..end] : preview[..end].TrimEnd() + " …";
        }

        // Never between the two halves of a surrogate pair: the text block would draw the lone half as a box.
        return preview.Length <= maxChars ? preview : preview[..(char.IsHighSurrogate(preview[maxChars - 1]) ? maxChars - 1 : maxChars)];
    }

    /// <summary>The same for a search: from the line with the first hit on, when that is further down than the item's lines reach.</summary>
    /// <param name="width">About how many characters fit into a line.</param>
    public static string For(string preview, int lines, SearchMatcher search, int width)
    {
        if (search.MatchSpans(preview) is not { Count: > 0 } hits)
        {
            return For(preview, lines);
        }

        int hit = hits.Min(span => span.Start);
        int start = hit == 0 ? 0 : preview.LastIndexOf('\n', hit - 1) + 1;

        // EnumerateLines gives an empty line more at the end.
        int above = ((hit - start) / width) - 1;
        foreach (var line in preview.AsSpan(0, start).EnumerateLines())
        {
            above += Math.Max(1, (line.Length + width - 1) / width);
        }

        if (above < lines)
        {
            return For(preview, lines);
        }

        if (hit - start > width)
        {
            int word = preview.IndexOf(' ', hit - CharsBeforeHit, CharsBeforeHit);
            start = word >= 0 ? word + 1 : hit;
        }

        return "… " + For(preview[start..].TrimStart(), lines);
    }
}
