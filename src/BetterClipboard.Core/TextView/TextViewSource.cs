using System.Text;

namespace BetterClipboard.Core.TextView;

/// <summary>A text on its way to the viewer: what it is written in, and whether there is a formatted look to offer.</summary>
public sealed class TextViewSource
{
    /// <summary>Longer Markdown is not drawn as a document.</summary>
    public const int MarkdownMaxChars = 100_000;

    private TextViewSource(string text, TextLanguage language, string? reindented)
    {
        Text = text;
        Language = language;
        Reindented = reindented;
    }

    /// <summary>The text with <c>\n</c> for every line break.</summary>
    public string Text { get; }

    public TextLanguage Language { get; }

    /// <summary>JSON or XML with its lines indented; null when the text is something else, does not parse or is indented already.</summary>
    public string? Reindented { get; }

    public bool HasFormattedLook => Language == TextLanguage.Markdown ? Text.Length <= MarkdownMaxChars : Reindented is not null;

    public static TextViewSource Create(string text, CancellationToken cancellationToken = default)
    {
        text = Normalize(text);
        var language = TextLanguageDetector.Detect(text);
        cancellationToken.ThrowIfCancellationRequested();
        return new TextViewSource(text, language, StructuredTextFormatter.Format(text, language, cancellationToken));
    }

    internal static string Normalize(string text)
    {
        if (text.AsSpan().IndexOfAny('\r', '\u2028', '\u2029') < 0 && !text.StartsWith('\uFEFF'))
        {
            return text;
        }

        return new StringBuilder(text, text.StartsWith('\uFEFF') ? 1 : 0, text.Length - (text.StartsWith('\uFEFF') ? 1 : 0), text.Length)
            .Replace("\r\n", "\n").Replace('\r', '\n').Replace('\u2028', '\n').Replace('\u2029', '\n').ToString();
    }
}
