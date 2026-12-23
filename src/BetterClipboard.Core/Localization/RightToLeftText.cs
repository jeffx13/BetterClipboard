using System.Text;

namespace BetterClipboard.Core.Localization;

/// <summary>
/// Hebrew and other right-to-left texts in a line that may start with a Latin word. Unicode's invisible direction characters
/// make such a text read in its own order.
/// </summary>
internal static class RightToLeftText
{
    private const char StartRightToLeft = '\u202B';
    private const char End = '\u202C';
    private const char LeftToRightMark = '\u200E';

    public static string Embed(string text) => StartRightToLeft + KeepTrailingSignsWithTheirWord(text) + End;

    public static string KeepLeftToRight(string text) => LeftToRightMark + text + LeftToRightMark;

    /// <summary>The same care for values put into a text that is embedded already.</summary>
    public static string Finish(string formatted) => formatted.Contains(StartRightToLeft) ? KeepTrailingSignsWithTheirWord(formatted) : formatted;

    public static bool HoldsRightToLeftText(string text)
    {
        foreach (Rune rune in text.EnumerateRunes())
        {
            int value = rune.Value;
            if (value is 0x200F or 0x061C
                || (Rune.IsLetter(rune)
                    && value is (>= 0x0590 and <= 0x08FF) or (>= 0xFB1D and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFF)
                        or (>= 0x10800 and <= 0x10FFF) or (>= 0x1E800 and <= 0x1EFFF)))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Without a mark after them, the signs of "Notepad++" or "C#" jump to the word's other side.</summary>
    internal static string KeepTrailingSignsWithTheirWord(string text)
    {
        StringBuilder? result = null;
        int copied = 0;
        for (int i = 1; i < text.Length; i++)
        {
            if (text[i] is not ('+' or '#') || !char.IsAsciiLetter(text[i - 1]))
            {
                continue;
            }

            int end = i;
            while (end < text.Length && text[end] is '+' or '#')
            {
                end++;
            }

            if (end == text.Length || !(char.IsAsciiLetterOrDigit(text[end]) || text[end] == LeftToRightMark))
            {
                result ??= new StringBuilder(text.Length + 4);
                result.Append(text, copied, end - copied).Append(LeftToRightMark);
                copied = end;
            }

            i = end - 1;
        }

        return result is null ? text : result.Append(text, copied, text.Length - copied).ToString();
    }
}
