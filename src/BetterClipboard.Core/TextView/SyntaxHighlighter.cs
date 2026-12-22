namespace BetterClipboard.Core.TextView;

/// <summary>Colors code for the viewer. It never judges whether the code is valid.</summary>
public static partial class SyntaxHighlighter
{
    /// <summary>What comes after stays without colors.</summary>
    public const int MaxChars = 2_000_000;

    private const int CancellationStride = 65_536;

    public static IReadOnlyList<SyntaxToken> Tokenize(string text, TextLanguage language, CancellationToken cancellationToken = default)
    {
        int limit = Math.Min(text.Length, MaxChars);
        if (limit == 0 || language is TextLanguage.Markdown or TextLanguage.PlainText)
        {
            return [];
        }

        var sink = new TokenSink(cancellationToken);
        switch (language)
        {
            case TextLanguage.Xml:
                LexMarkup(text, limit, html: false, sink);
                break;
            case TextLanguage.Html:
                LexMarkup(text, limit, html: true, sink);
                break;
            case TextLanguage.Json:
                LexJson(text, 0, limit, sink);
                break;
            case TextLanguage.Yaml:
                LexYaml(text, limit, sink);
                break;
            case TextLanguage.Ini:
                LexIni(text, limit, sink);
                break;
            case TextLanguage.Diff:
                LexDiff(text, limit, sink);
                break;
            case TextLanguage.Css:
                LexCss(text, limit, sink);
                break;
            default:
                if (SpecOf(language) is { } spec)
                {
                    LexGeneric(text, limit, spec, sink);
                }

                break;
        }

        return sink.Tokens;
    }

    /// <summary>Joins neighbors of the same kind, so that there is less to draw.</summary>
    private sealed class TokenSink
    {
        private readonly CancellationToken cancellationToken;

        private int nextCheck = CancellationStride;

        public TokenSink(CancellationToken cancellationToken) => this.cancellationToken = cancellationToken;

        public List<SyntaxToken> Tokens { get; } = [];

        public void Add(int start, int end, TokenKind kind)
        {
            if (end <= start || kind == TokenKind.Text)
            {
                return;
            }

            if (Tokens.Count > 0 && Tokens[^1] is var last && last.Kind == kind && last.End == start)
            {
                Tokens[^1] = last with { Length = end - last.Start };
            }
            else
            {
                Tokens.Add(new SyntaxToken(start, end - start, kind));
            }

            Check(end);
        }

        public void Check(int position)
        {
            if (position >= nextCheck)
            {
                cancellationToken.ThrowIfCancellationRequested();
                nextCheck = position + CancellationStride;
            }
        }
    }

    private static int LineEnd(string text, int index, int limit)
    {
        int end = text.IndexOf('\n', index, limit - index);
        return end < 0 ? limit : end;
    }

    private static bool At(string text, int index, int limit, string value, bool ignoreCase = false) =>
        index + value.Length <= limit &&
        string.Compare(text, index, value, 0, value.Length, ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) == 0;

    private static bool IsIdentifierStart(char c) => char.IsLetter(c) || c == '_';

    private static bool IsIdentifierPart(char c) => char.IsLetterOrDigit(c) || c == '_';

    private static int ScanNumber(string text, int index, int limit)
    {
        int i = index;
        if (text[i] == '0' && i + 1 < limit && text[i + 1] is 'x' or 'X' or 'b' or 'B' or 'o' or 'O')
        {
            i += 2;
            while (i < limit && (char.IsAsciiHexDigit(text[i]) || text[i] == '_'))
            {
                i++;
            }
        }
        else
        {
            while (i < limit && (char.IsAsciiDigit(text[i]) || text[i] == '_'))
            {
                i++;
            }

            if (i + 1 < limit && text[i] == '.' && char.IsAsciiDigit(text[i + 1]))
            {
                i++;
                while (i < limit && (char.IsAsciiDigit(text[i]) || text[i] == '_'))
                {
                    i++;
                }
            }

            if (i + 1 < limit && text[i] is 'e' or 'E' && (char.IsAsciiDigit(text[i + 1]) || (text[i + 1] is '+' or '-' && i + 2 < limit && char.IsAsciiDigit(text[i + 2]))))
            {
                i += 2;
                while (i < limit && char.IsAsciiDigit(text[i]))
                {
                    i++;
                }
            }
        }

        // A suffix: type letters (u, L, f, m, n) or a CSS unit (px, em, %), never more than a few letters.
        int suffix = i;
        while (i < limit && i - suffix < 4 && (char.IsAsciiLetter(text[i]) || text[i] == '%'))
        {
            i++;
        }

        return i;
    }

    private static int ScanString(string text, int index, int limit, char escape, bool doubledQuotes, bool multiline)
    {
        char quote = text[index];
        int i = index + 1;
        while (i < limit)
        {
            char c = text[i];
            if (escape != '\0' && c == escape && i + 1 < limit)
            {
                i += 2;
                continue;
            }

            if (c == quote)
            {
                if (doubledQuotes && i + 1 < limit && text[i + 1] == quote)
                {
                    i += 2;
                    continue;
                }

                return i + 1;
            }

            if (c == '\n' && !multiline)
            {
                return i;
            }

            i++;
        }

        return limit;
    }
}
