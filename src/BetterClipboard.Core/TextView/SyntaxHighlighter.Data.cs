namespace BetterClipboard.Core.TextView;

public static partial class SyntaxHighlighter
{
    private static void LexJson(string text, int start, int limit, TokenSink sink)
    {
        int i = start;
        while (i < limit)
        {
            sink.Check(i);
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c is '"' or '\'')
            {
                int end = ScanString(text, i, limit, '\\', doubledQuotes: false, multiline: false);
                sink.Add(i, end, IsFollowedByColon(text, end, limit) ? TokenKind.Key : TokenKind.String);
                i = end;
                continue;
            }

            if (At(text, i, limit, "//"))
            {
                int end = LineEnd(text, i, limit);
                sink.Add(i, end, TokenKind.Comment);
                i = end;
                continue;
            }

            if (At(text, i, limit, "/*"))
            {
                int close = text.IndexOf("*/", i + 2, limit - i - 2, StringComparison.Ordinal);
                int end = close < 0 ? limit : close + 2;
                sink.Add(i, end, TokenKind.Comment);
                i = end;
                continue;
            }

            if (char.IsAsciiDigit(c) || (c is '-' or '+' or '.' && i + 1 < limit && char.IsAsciiDigit(text[i + 1])))
            {
                int end = ScanNumber(text, c is '-' or '+' ? i + 1 : i, limit);
                sink.Add(i, end, TokenKind.Number);
                i = end;
                continue;
            }

            if (IsIdentifierStart(c) || c == '$')
            {
                int end = i + 1;
                while (end < limit && (IsIdentifierPart(text[end]) || text[end] == '$'))
                {
                    end++;
                }

                var word = text.AsSpan(i, end - i);
                var kind = word is "true" or "false" or "null" or "NaN" or "Infinity" ? TokenKind.Literal
                    : IsFollowedByColon(text, end, limit) ? TokenKind.Key
                    : TokenKind.Text;
                sink.Add(i, end, kind);
                i = end;
                continue;
            }

            if (c is '{' or '}' or '[' or ']' or ':' or ',')
            {
                sink.Add(i, i + 1, TokenKind.Punctuation);
            }

            i++;
        }
    }

    private static bool IsFollowedByColon(string text, int index, int limit)
    {
        while (index < limit && text[index] is ' ' or '\t')
        {
            index++;
        }

        return index < limit && text[index] == ':';
    }

    private static void LexYaml(string text, int limit, TokenSink sink)
    {
        int lineStart = 0;
        while (lineStart < limit)
        {
            int lineEnd = LineEnd(text, lineStart, limit);
            int i = lineStart;
            while (i < lineEnd && text[i] is ' ' or '\t')
            {
                i++;
            }

            if (i < lineEnd && text[i] == '#')
            {
                sink.Add(i, lineEnd, TokenKind.Comment);
            }
            else if (i == lineStart && (At(text, i, lineEnd, "---") || At(text, i, lineEnd, "...")))
            {
                sink.Add(i, i + 3, TokenKind.Heading);
                LexYamlValue(text, i + 3, lineEnd, sink);
            }
            else
            {
                // List dashes ("- - item" nests).
                while (i + 1 < lineEnd && text[i] == '-' && text[i + 1] is ' ' or '\t')
                {
                    sink.Add(i, i + 1, TokenKind.Punctuation);
                    i += 2;
                    while (i < lineEnd && text[i] is ' ' or '\t')
                    {
                        i++;
                    }
                }

                if (i + 1 == lineEnd && text[i] == '-')
                {
                    sink.Add(i, i + 1, TokenKind.Punctuation);
                }
                else
                {
                    int colon = FindYamlKeyColon(text, i, lineEnd);
                    if (colon > i)
                    {
                        sink.Add(i, colon, TokenKind.Key);
                        sink.Add(colon, colon + 1, TokenKind.Punctuation);
                        LexYamlValue(text, colon + 1, lineEnd, sink);
                    }
                    else
                    {
                        LexYamlValue(text, i, lineEnd, sink);
                    }
                }
            }

            lineStart = lineEnd + 1;
        }
    }

    /// <returns>-1 when the line has no key.</returns>
    private static int FindYamlKeyColon(string text, int start, int lineEnd)
    {
        int i = start;
        if (i < lineEnd && text[i] is '"' or '\'')
        {
            i = ScanString(text, i, lineEnd, text[i] == '"' ? '\\' : '\0', doubledQuotes: text[i] == '\'', multiline: false);
            while (i < lineEnd && text[i] is ' ' or '\t')
            {
                i++;
            }

            return i < lineEnd && text[i] == ':' ? i : -1;
        }

        if (i < lineEnd && text[i] is '{' or '[' or '|' or '>' or '&' or '*' or '!' or '#' or '%' or '@' or '`')
        {
            return -1;
        }

        for (; i < lineEnd; i++)
        {
            if (text[i] == ':' && (i + 1 == lineEnd || text[i + 1] is ' ' or '\t'))
            {
                return i;
            }

            if (text[i] == '#' && i > start && text[i - 1] is ' ' or '\t')
            {
                return -1;
            }
        }

        return -1;
    }

    private static void LexYamlValue(string text, int start, int lineEnd, TokenSink sink)
    {
        int i = start;
        while (i < lineEnd && text[i] is ' ' or '\t')
        {
            i++;
        }

        // Added after the value, because tokens come in the order of the text.
        int valueEnd = FindTrailingComment(text, i, lineEnd, "#");
        LexYamlScalar(text, i, valueEnd, sink);
        sink.Add(valueEnd, lineEnd, TokenKind.Comment);
    }

    private static int FindTrailingComment(string text, int start, int lineEnd, string markers)
    {
        char quote = '\0';
        for (int j = start; j < lineEnd; j++)
        {
            char c = text[j];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
                else if (c == '\\' && quote == '"')
                {
                    j++;
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (markers.Contains(c) && (j == start || text[j - 1] is ' ' or '\t'))
            {
                return j;
            }
        }

        return lineEnd;
    }

    private static void LexYamlScalar(string text, int i, int valueEnd, TokenSink sink)
    {
        while (i < valueEnd)
        {
            char c = text[i];
            if (c is ' ' or '\t')
            {
                i++;
                continue;
            }

            if (c is '"' or '\'')
            {
                int end = ScanString(text, i, valueEnd, c == '"' ? '\\' : '\0', doubledQuotes: c == '\'', multiline: false);
                sink.Add(i, end, TokenKind.String);
                i = end;
                continue;
            }

            if (c is '{' or '[')
            {
                LexJson(text, i, valueEnd, sink);
                return;
            }

            if (c is '|' or '>')
            {
                sink.Add(i, valueEnd, TokenKind.Punctuation);
                return;
            }

            if (c is '&' or '*' or '!')
            {
                int end = i + 1;
                while (end < valueEnd && !char.IsWhiteSpace(text[end]))
                {
                    end++;
                }

                sink.Add(i, end, c == '!' ? TokenKind.Type : TokenKind.Variable);
                i = end;
                continue;
            }

            // A plain scalar: the rest of the value, colored as a number, a literal or a string.
            int scalarEnd = valueEnd;
            while (scalarEnd > i && text[scalarEnd - 1] is ' ' or '\t' or '\r')
            {
                scalarEnd--;
            }

            var scalar = text.AsSpan(i, scalarEnd - i);
            var kind = IsYamlLiteral(scalar) ? TokenKind.Literal
                : IsNumeric(scalar) ? TokenKind.Number
                : TokenKind.String;
            sink.Add(i, scalarEnd, kind);
            return;
        }
    }

    private static bool IsYamlLiteral(ReadOnlySpan<char> scalar) =>
        scalar is "~" ||
        scalar.Equals("true", StringComparison.OrdinalIgnoreCase) || scalar.Equals("false", StringComparison.OrdinalIgnoreCase) ||
        scalar.Equals("null", StringComparison.OrdinalIgnoreCase) || scalar.Equals("yes", StringComparison.OrdinalIgnoreCase) ||
        scalar.Equals("no", StringComparison.OrdinalIgnoreCase) || scalar.Equals("on", StringComparison.OrdinalIgnoreCase) ||
        scalar.Equals("off", StringComparison.OrdinalIgnoreCase);

    private static bool IsNumeric(ReadOnlySpan<char> value)
    {
        if (value.Length == 0)
        {
            return false;
        }

        int start = value[0] is '-' or '+' ? 1 : 0;
        if (start >= value.Length || !(char.IsAsciiDigit(value[start]) || (value[start] == '.' && start + 1 < value.Length && char.IsAsciiDigit(value[start + 1]))))
        {
            return false;
        }

        var asText = value.ToString();
        return ScanNumber(asText, start, asText.Length) == asText.Length;
    }

    private static void LexIni(string text, int limit, TokenSink sink)
    {
        int lineStart = 0;
        while (lineStart < limit)
        {
            int lineEnd = LineEnd(text, lineStart, limit);
            int i = lineStart;
            while (i < lineEnd && text[i] is ' ' or '\t')
            {
                i++;
            }

            if (i < lineEnd)
            {
                char c = text[i];
                if (c is ';' or '#')
                {
                    sink.Add(i, lineEnd, TokenKind.Comment);
                }
                else if (c == '[')
                {
                    int close = text.LastIndexOf(']', lineEnd - 1, lineEnd - i);
                    int end = close < 0 ? lineEnd : close + 1;
                    sink.Add(i, end, TokenKind.Heading);
                    int comment = end < lineEnd ? text.IndexOfAny([';', '#'], end, lineEnd - end) : -1;
                    if (comment >= 0)
                    {
                        sink.Add(comment, lineEnd, TokenKind.Comment);
                    }
                }
                else
                {
                    int separator = text.IndexOfAny(['=', ':'], i, lineEnd - i);
                    if (separator > i)
                    {
                        int keyEnd = separator;
                        while (keyEnd > i && text[keyEnd - 1] is ' ' or '\t')
                        {
                            keyEnd--;
                        }

                        sink.Add(i, keyEnd, TokenKind.Key);
                        sink.Add(separator, separator + 1, TokenKind.Punctuation);
                        LexIniValue(text, separator + 1, lineEnd, sink);
                    }
                }
            }

            lineStart = lineEnd + 1;
        }
    }

    private static void LexIniValue(string text, int start, int lineEnd, TokenSink sink)
    {
        int i = start;
        while (i < lineEnd && text[i] is ' ' or '\t')
        {
            i++;
        }

        if (i >= lineEnd)
        {
            return;
        }

        // The comment's token comes after the value's: tokens must come in text order.
        int commentStart = FindTrailingComment(text, i, lineEnd, ";#");
        if (text[i] is '"' or '\'' or '[' or '{')
        {
            LexJson(text, i, commentStart, sink);
        }
        else
        {
            int valueEnd = commentStart;
            while (valueEnd > i && text[valueEnd - 1] is ' ' or '\t' or '\r')
            {
                valueEnd--;
            }

            var value = text.AsSpan(i, valueEnd - i);
            var kind = value is "true" or "false" ? TokenKind.Literal : IsNumeric(value) ? TokenKind.Number : TokenKind.String;
            sink.Add(i, valueEnd, kind);
        }

        sink.Add(commentStart, lineEnd, TokenKind.Comment);
    }

    private static void LexDiff(string text, int limit, TokenSink sink)
    {
        int lineStart = 0;
        while (lineStart < limit)
        {
            int lineEnd = LineEnd(text, lineStart, limit);
            if (lineEnd > lineStart)
            {
                var kind = At(text, lineStart, lineEnd, "+++") || At(text, lineStart, lineEnd, "---") ||
                           At(text, lineStart, lineEnd, "diff ") || At(text, lineStart, lineEnd, "index ") ||
                           At(text, lineStart, lineEnd, "@@") || At(text, lineStart, lineEnd, "new file mode") ||
                           At(text, lineStart, lineEnd, "deleted file mode") || At(text, lineStart, lineEnd, "rename ") ||
                           At(text, lineStart, lineEnd, "similarity index") || At(text, lineStart, lineEnd, "Binary files")
                    ? TokenKind.Heading
                    : text[lineStart] switch
                    {
                        '+' => TokenKind.Inserted,
                        '-' => TokenKind.Deleted,
                        '\\' => TokenKind.Comment,
                        _ => TokenKind.Text,
                    };
                sink.Add(lineStart, lineEnd, kind);
            }

            lineStart = lineEnd + 1;
        }
    }
}
