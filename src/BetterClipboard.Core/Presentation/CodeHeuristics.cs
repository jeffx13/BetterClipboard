using System.Text.RegularExpressions;
using BetterClipboard.Core.TextView;

namespace BetterClipboard.Core.Presentation;

/// <summary>Decides the font of a text. Like the language's guess, it takes a text for prose when in doubt.</summary>
public static partial class CodeHeuristics
{
    /// <summary>More than a card shows; every line costs some seventy patterns.</summary>
    private const int SampleChars = 1000;

    public static bool LooksLikeCode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string sample = text.Length > SampleChars ? text[..SampleChars] : text;
        if (TextLanguageDetector.Detect(sample) is not (TextLanguage.PlainText or TextLanguage.Markdown))
        {
            return true;
        }

        // A language it does not know, or JSON and XML that are cut off.
        int lines = 0;
        int codeLines = 0;
        foreach (string line in sample.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            lines++;
            codeLines += CodeLine().IsMatch(line) ? 1 : 0;
        }

        return codeLines * 2 >= lines;
    }

    /// <summary>A tag, a JSON name, a comment or a stack trace's "at" first, or an ending that sentences do not have.</summary>
    [GeneratedRegex("""^(</?[A-Za-z]|[\[{\s]*"[^"]*"\s*:|//|at \S+ ?\()|([;{}\[]|[}\]],)$""", RegexOptions.CultureInvariant)]
    private static partial Regex CodeLine();
}
