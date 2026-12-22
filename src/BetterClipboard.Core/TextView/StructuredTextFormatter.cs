using System.Text;
using System.Xml;

namespace BetterClipboard.Core.TextView;

/// <summary>
/// Puts XML and JSON on lines of their own with two spaces for each level. Every token keeps its characters; a .NET writer would
/// write them its own way.
/// </summary>
public static class StructuredTextFormatter
{
    public const int MaxChars = 4_000_000;

    /// <summary>Deeper texts would end up as mostly blanks.</summary>
    internal const int MaxDepth = 256;

    private const string Indent = "  ";

    /// <returns>Null when the text is neither XML nor JSON, does not parse or is indented already.</returns>
    public static string? Format(string text, TextLanguage language, CancellationToken cancellationToken = default)
    {
        if (text.Length == 0 || text.Length > MaxChars)
        {
            return null;
        }

        string? result = language switch
        {
            TextLanguage.Json => FormatJson(text, cancellationToken),
            TextLanguage.Xml => FormatXml(text, cancellationToken),
            _ => null,
        };

        return result?.TrimEnd() == text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() ? null : result;
    }

    /// <returns>Null when it is no valid JSON.</returns>
    private static string? FormatJson(string text, CancellationToken cancellationToken)
    {
        if (!TextLanguageDetector.IsJson(text, isWhole: true))
        {
            return null;
        }

        var output = new StringBuilder(text.Length + (text.Length / 4));
        int depth = 0;
        bool lineHasContent = false;
        int breakStart = -1;  // where the last line break began in the output, while nothing has followed it yet
        int previousEnd = 0;  // where the last token ended in the source
        int i = 0;

        // Starts a new line at the current depth unless the line is still empty.
        void NewLine()
        {
            if (lineHasContent)
            {
                breakStart = output.Length;
                output.Append('\n');
                output.Append(' ', depth * Indent.Length);
                lineHasContent = false;
            }
        }

        // Writes a token's exact characters.
        void Write(int start, int length)
        {
            output.Append(text, start, length);
            lineHasContent = true;
            breakStart = -1;
        }

        while (i < text.Length)
        {
            if ((i & 0xFFFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            if (c == '/' && i + 1 < text.Length && text[i + 1] is '/' or '*')
            {
                // A comment stays with what it follows.
                bool lineComment = text[i + 1] == '/';
                int close = lineComment ? text.IndexOf('\n', i) : text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                int commentEnd = close < 0 ? text.Length : lineComment ? close : close + 2;
                bool sameLine = breakStart >= 0 && text.IndexOf('\n', previousEnd, i - previousEnd) < 0;
                if (sameLine)
                {
                    output.Length = breakStart;
                }

                if (sameLine || (lineHasContent && output[^1] != ' '))
                {
                    output.Append(' ');
                }

                Write(i, commentEnd - i);
                if (lineComment || sameLine)
                {
                    NewLine();
                }

                previousEnd = i = commentEnd;
                continue;
            }

            // A value that follows a closed top-level value (JSON Lines: several values in a row) starts its own line.
            if (depth == 0 && lineHasContent && c is not (',' or ':' or '}' or ']'))
            {
                NewLine();
            }

            int end = i + 1;
            switch (c)
            {
                case '{' or '[':
                {
                    // An empty container stays on one line: {} and [].
                    int next = SkipJsonBlanks(text, i + 1);
                    if (next < text.Length && text[next] == (c == '{' ? '}' : ']'))
                    {
                        Write(i, 1);
                        Write(next, 1);
                        end = next + 1;
                        break;
                    }

                    Write(i, 1);
                    depth++;
                    NewLine();
                    break;
                }

                case '}' or ']':
                    depth = Math.Max(0, depth - 1);
                    NewLine();
                    Write(i, 1);
                    break;
                case ',':
                    Write(i, 1);
                    NewLine();
                    break;
                case ':':
                    output.Append(": ");
                    breakStart = -1;
                    break;
                case '"' or '\'':
                    end = SkipJsonString(text, i);
                    Write(i, end - i);
                    break;
                default:
                    while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not (',' or ':' or '{' or '}' or '[' or ']' or '"' or '\'' or '/'))
                    {
                        end++;
                    }

                    Write(i, end - i);
                    break;
            }

            previousEnd = i = end;
        }

        return output.ToString();
    }

    private static int SkipJsonBlanks(string text, int index)
    {
        while (index < text.Length && char.IsWhiteSpace(text[index]))
        {
            index++;
        }

        return index;
    }

    private static int SkipJsonString(string text, int index)
    {
        char quote = text[index];
        for (int i = index + 1; i < text.Length; i++)
        {
            if (text[i] == '\\')
            {
                i++;
            }
            else if (text[i] == quote)
            {
                return i + 1;
            }
        }

        return text.Length;
    }

    private enum XmlPieceKind
    {
        Text,

        Start,

        Empty,

        End,

        Other,

        CData,
    }

    private sealed class XmlNode
    {
        public required XmlPieceKind Kind { get; init; }

        public required int Start { get; init; }

        public int End { get; set; }

        public int ContentStart { get; init; }

        public int ContentEnd { get; set; }

        public List<XmlNode> Children { get; } = [];

        public bool Preserve { get; init; }
    }

    /// <returns>Null when it is not well formed.</returns>
    private static string? FormatXml(string text, CancellationToken cancellationToken)
    {
        if (!IsWellFormedXml(text))
        {
            return null;
        }

        var root = new XmlNode { Kind = XmlPieceKind.Start, Start = 0, ContentStart = 0 };
        var open = new Stack<XmlNode>();
        open.Push(root);
        int i = 0;
        while (i < text.Length)
        {
            if ((i & 0xFFFF) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            var (kind, end) = ReadXmlPiece(text, i);
            var parent = open.Peek();
            switch (kind)
            {
                case XmlPieceKind.Start when open.Count > MaxDepth:
                    return null;
                case XmlPieceKind.Start:
                    var element = new XmlNode
                    {
                        Kind = XmlPieceKind.Start,
                        Start = i,
                        ContentStart = end,
                        Preserve = text.AsSpan(i, end - i).Contains("xml:space=\"preserve\"", StringComparison.Ordinal) ||
                                   text.AsSpan(i, end - i).Contains("xml:space='preserve'", StringComparison.Ordinal),
                    };
                    parent.Children.Add(element);
                    open.Push(element);
                    break;
                case XmlPieceKind.End:
                    if (open.Count > 1)
                    {
                        var closed = open.Pop();
                        closed.ContentEnd = i;
                        closed.End = end;
                    }

                    break;
                default:
                    parent.Children.Add(new XmlNode { Kind = kind, Start = i, End = end, ContentStart = i, ContentEnd = end });
                    break;
            }

            i = end;
        }

        var output = new StringBuilder(text.Length + (text.Length / 4));
        WriteXmlChildren(text, root, 0, output);
        return output.ToString();
    }

    private static bool IsWellFormedXml(string text)
    {
        try
        {
            var settings = new XmlReaderSettings
            {
                ConformanceLevel = ConformanceLevel.Fragment,
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                IgnoreWhitespace = false,
                CheckCharacters = false,
            };
            using var reader = XmlReader.Create(new StringReader(text), settings);
            bool element = false;
            while (reader.Read())
            {
                element |= reader.NodeType == XmlNodeType.Element;
            }

            return element;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static (XmlPieceKind Kind, int End) ReadXmlPiece(string text, int index)
    {
        if (text[index] != '<')
        {
            int next = text.IndexOf('<', index);
            return (XmlPieceKind.Text, next < 0 ? text.Length : next);
        }

        if (string.CompareOrdinal(text, index, "<!--", 0, 4) == 0)
        {
            int close = text.IndexOf("-->", index + 4, StringComparison.Ordinal);
            return (XmlPieceKind.Other, close < 0 ? text.Length : close + 3);
        }

        if (string.CompareOrdinal(text, index, "<![CDATA[", 0, 9) == 0)
        {
            int close = text.IndexOf("]]>", index + 9, StringComparison.Ordinal);
            return (XmlPieceKind.CData, close < 0 ? text.Length : close + 3);
        }

        if (string.CompareOrdinal(text, index, "<?", 0, 2) == 0)
        {
            int close = text.IndexOf("?>", index + 2, StringComparison.Ordinal);
            return (XmlPieceKind.Other, close < 0 ? text.Length : close + 2);
        }

        if (string.CompareOrdinal(text, index, "<!", 0, 2) == 0)
        {
            // A declaration may hold an internal subset in brackets, with '>' inside it.
            int depth = 0;
            for (int i = index + 2; i < text.Length; i++)
            {
                if (text[i] == '[')
                {
                    depth++;
                }
                else if (text[i] == ']')
                {
                    depth--;
                }
                else if (text[i] == '>' && depth <= 0)
                {
                    return (XmlPieceKind.Other, i + 1);
                }
            }

            return (XmlPieceKind.Other, text.Length);
        }

        bool endTag = index + 1 < text.Length && text[index + 1] == '/';
        char quote = '\0';
        for (int i = index + 1; i < text.Length; i++)
        {
            char c = text[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                return (endTag ? XmlPieceKind.End : text[i - 1] == '/' ? XmlPieceKind.Empty : XmlPieceKind.Start, i + 1);
            }
        }

        return (endTag ? XmlPieceKind.End : XmlPieceKind.Start, text.Length);
    }

    private static void WriteXmlChildren(string text, XmlNode node, int depth, StringBuilder output)
    {
        foreach (var child in node.Children)
        {
            if (child.Kind == XmlPieceKind.Text && string.IsNullOrWhiteSpace(text.AsSpan(child.Start, child.End - child.Start).ToString()))
            {
                continue;
            }

            if (output.Length > 0)
            {
                output.Append('\n');
            }

            output.Append(' ', depth * Indent.Length);
            if (child.Kind != XmlPieceKind.Start || HoldsText(text, child) || child.Preserve || child.Children.Count == 0)
            {
                // Text, markup without content, and elements that hold text: exactly as copied.
                output.Append(text, child.Start, child.End - child.Start);
                continue;
            }

            output.Append(text, child.Start, child.ContentStart - child.Start);
            WriteXmlChildren(text, child, depth + 1, output);
            output.Append('\n');
            output.Append(' ', depth * Indent.Length);
            output.Append(text, child.ContentEnd, child.End - child.ContentEnd);
        }
    }

    private static bool HoldsText(string text, XmlNode element)
    {
        foreach (var child in element.Children)
        {
            if (child.Kind == XmlPieceKind.CData ||
                (child.Kind == XmlPieceKind.Text && !text.AsSpan(child.Start, child.End - child.Start).IsWhiteSpace()))
            {
                return true;
            }
        }

        return false;
    }
}
