using BetterClipboard.Core.Content;
using BetterClipboard.Core.Settings;

namespace BetterClipboard.Core.Presentation;

/// <summary>Only as much of a preview as the item's lines can show, and one line more, so that the text ends with "…" where it goes on.</summary>
public static class CardPreview
{
    public const int MaxCharsPerLine = 500;

    public static CardPreviewPart For(string preview, int lines)
    {
        int keptLines = Math.Clamp(lines, 1, AppSettings.MaxLinesPerCard) + 1;

        // A preview's lines end with "\n" alone.
        int end = preview.Length;
        int lineBreak = -1;
        for (int line = 0; line < keptLines; line++)
        {
            lineBreak = preview.IndexOf('\n', lineBreak + 1);
            if (lineBreak < 0)
            {
                break;
            }
        }

        if (lineBreak >= 0)
        {
            end = lineBreak;
        }

        int maxChars = keptLines * MaxCharsPerLine;
        if (end > maxChars)
        {
            // Never between the two halves of a surrogate pair: the text block would draw the lone half as a box.
            end = char.IsHighSurrogate(preview[maxChars - 1]) ? maxChars - 1 : maxChars;
        }

        return end < preview.Length ? new CardPreviewPart(preview[..end], IsCut: true) : new CardPreviewPart(preview, IsCut: false);
    }
}

public readonly record struct CardPreviewPart(string Text, bool IsCut);
