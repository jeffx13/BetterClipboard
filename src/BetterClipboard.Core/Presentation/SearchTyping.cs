using System.Globalization;
using System.Text;

namespace BetterClipboard.Core.Presentation;

/// <summary>Typing into the search box while it does not have the keyboard: the panel draws the caret itself, always at the end.</summary>
public static class SearchTyping
{
    /// <summary>A key held down for minutes must not grow the text without end.</summary>
    public const int MaxLength = 4000;

    /// <summary>Ctrl+letter and Enter arrive as control characters, which never belong in a search.</summary>
    public static string Append(string? current, string? typed)
    {
        current ??= string.Empty;
        if (string.IsNullOrEmpty(typed) || current.Length >= MaxLength)
        {
            return current;
        }

        var builder = new StringBuilder(current, Math.Min(MaxLength, current.Length + typed.Length));
        foreach (char c in typed)
        {
            if (builder.Length >= MaxLength)
            {
                break;
            }

            if (!char.IsControl(c))
            {
                builder.Append(c);
            }
        }

        // A surrogate pair cut by the length limit leaves a lone high surrogate: drop it rather than search for it.
        if (builder.Length > 0 && char.IsHighSurrogate(builder[^1]) && builder.Length > current.Length)
        {
            builder.Length--;
        }

        return builder.ToString();
    }

    public static string? ReplaceAll(string? typed)
    {
        string replacement = Append(string.Empty, typed);
        return replacement.Length == 0 ? null : replacement;
    }

    public static string EraseLast(string? current)
    {
        if (string.IsNullOrEmpty(current))
        {
            return string.Empty;
        }

        // The start of the last text element: everything before it stays.
        int last = 0;
        var elements = StringInfo.GetTextElementEnumerator(current);
        while (elements.MoveNext())
        {
            last = elements.ElementIndex;
        }

        return current[..last];
    }

    public static string EraseLastWord(string? current)
    {
        if (string.IsNullOrEmpty(current))
        {
            return string.Empty;
        }

        // Text elements, so a word with accents or an emoji goes whole.
        var starts = new List<int>();
        var elements = StringInfo.GetTextElementEnumerator(current);
        while (elements.MoveNext())
        {
            starts.Add(elements.ElementIndex);
        }

        int index = starts.Count - 1;
        while (index >= 0 && IsSpace(current, starts[index]))
        {
            index--;
        }

        if (index < 0)
        {
            return string.Empty;
        }

        bool word = IsWordElement(current, starts[index]);
        while (index >= 0 && !IsSpace(current, starts[index]) && IsWordElement(current, starts[index]) == word)
        {
            index--;
        }

        return index < 0 ? string.Empty : current[..starts[index + 1]];
    }

    private static bool IsSpace(string text, int start) => char.IsWhiteSpace(text, start);

    private static bool IsWordElement(string text, int start)
    {
        var category = CharUnicodeInfo.GetUnicodeCategory(text, start);
        return char.IsLetterOrDigit(text, start)
            || category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.ConnectorPunctuation;
    }
}
