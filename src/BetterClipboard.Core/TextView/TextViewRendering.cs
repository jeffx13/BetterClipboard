using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.TextView;

/// <summary>One look of a text: as it was copied, with colors when it is code, or formatted.</summary>
public sealed class TextViewRendering
{
    /// <summary>The language of a longer block of code in a document is not guessed.</summary>
    private const int FenceGuessMaxChars = 200_000;

    private readonly IReadOnlyList<MarkdownBlock>? document;
    private readonly Dictionary<MarkdownCodeBlock, IReadOnlyList<SyntaxToken>> blockTokens = new(ReferenceEqualityComparer.Instance);

    private TextViewRendering(string text, IReadOnlyList<SyntaxToken> tokens)
    {
        Text = text;
        Tokens = tokens;
    }

    internal TextViewRendering(string markdown, CancellationToken cancellationToken)
    {
        Text = markdown;
        Tokens = [];
        document = Prepare(MarkdownParser.Parse(markdown), cancellationToken);
    }

    public string Text { get; }

    /// <summary>The colored parts of <see cref="Text"/>.</summary>
    public IReadOnlyList<SyntaxToken> Tokens { get; }

    /// <summary>Drawn with headings, lists and tables; the plain <see cref="Text"/> does not show that.</summary>
    public bool IsDocument => document is not null;

    public static TextViewRendering Create(TextViewSource source, bool formatted, CancellationToken cancellationToken = default)
    {
        if (source.Language == TextLanguage.Markdown)
        {
            return formatted && source.HasFormattedLook ? new TextViewRendering(source.Text, cancellationToken) : new TextViewRendering(source.Text, []);
        }

        string text = formatted && source.Reindented is { } reindented ? reindented : source.Text;
        return new TextViewRendering(text, SyntaxHighlighter.Tokenize(text, source.Language, cancellationToken));
    }

    /// <param name="links">Gets the addresses of the links, for <see cref="RtfWriter.LinkOf"/>.</param>
    public string ToRtf(SyntaxPalette palette, TextViewStyle style, IList<Uri> links, CancellationToken cancellationToken = default) => document is { } blocks
        ? RtfWriter.Markdown(blocks, block => blockTokens.GetValueOrDefault(block) ?? [], palette, style, links, cancellationToken)
        : RtfWriter.Code(Text, Tokens, palette, style, cancellationToken);

    /// <summary>Colors the blocks of code, and makes tables of those drawn with blanks and lines inside a block of text.</summary>
    private List<MarkdownBlock> Prepare(IReadOnlyList<MarkdownBlock> blocks, CancellationToken cancellationToken)
    {
        var prepared = new List<MarkdownBlock>(blocks.Count);
        foreach (var block in blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            switch (block)
            {
                case MarkdownQuote quote:
                    prepared.Add(quote with { Blocks = Prepare(quote.Blocks, cancellationToken) });
                    break;
                case MarkdownCodeBlock code:
                    var language = TextLanguages.FromFenceInfo(code.Info)
                        ?? (code.Code.Length <= FenceGuessMaxChars ? TextLanguageDetector.Detect(code.Code) : TextLanguage.PlainText);
                    if (language is TextLanguage.Markdown or TextLanguage.PlainText)
                    {
                        prepared.AddRange(MarkdownParser.SplitTables(code));
                    }
                    else
                    {
                        blockTokens[code] = SyntaxHighlighter.Tokenize(code.Code, language, cancellationToken);
                        prepared.Add(code);
                    }

                    break;
                default:
                    prepared.Add(block);
                    break;
            }
        }

        return prepared;
    }
}
