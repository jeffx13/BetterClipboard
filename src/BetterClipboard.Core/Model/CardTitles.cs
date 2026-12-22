using System.Globalization;
using System.Text;

namespace BetterClipboard.Core.Model;

/// <summary>The title a user gives an item.</summary>
public static class CardTitles
{
    public const int MaxLength = 100;

    /// <summary>One line without control characters, at most <see cref="MaxLength"/> characters; null when nothing is left.</summary>
    public static string? Normalize(string? text)
    {
        var line = new StringBuilder();
        foreach (var rune in (text ?? string.Empty).EnumerateRunes())
        {
            if (Rune.IsWhiteSpace(rune) || Rune.IsControl(rune))
            {
                if (line.Length > 0 && line[^1] != ' ')
                {
                    line.Append(' ');
                }
            }
            else if (!IsDirectionControl(rune.Value))
            {
                line.Append(rune.ToString());
            }
        }

        string title = line.ToString().TrimEnd();
        var elements = new StringInfo(title);
        return title.Length == 0 ? null
            : elements.LengthInTextElements > MaxLength ? elements.SubstringByTextElements(0, MaxLength).TrimEnd()
            : title;
    }

    /// <summary>Embeddings, overrides and isolates would turn round the text after the title.</summary>
    private static bool IsDirectionControl(int codePoint) => codePoint is (>= 0x202A and <= 0x202E) or (>= 0x2066 and <= 0x2069);
}
