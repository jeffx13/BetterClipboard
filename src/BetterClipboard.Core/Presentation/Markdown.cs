using System.Text;

namespace BetterClipboard.Core.Presentation;

[Flags]
public enum MarkdownStyle
{
    None = 0,

    Bold = 1,

    Italic = 2,

    Code = 4,

    Strikethrough = 8,
}

/// <param name="Link">An http or https address; any other kind of link is plain text.</param>
public sealed record MarkdownInline(string Text, MarkdownStyle Style = MarkdownStyle.None, Uri? Link = null);

public abstract record MarkdownBlock;

public sealed record MarkdownParagraph(IReadOnlyList<MarkdownInline> Inlines, int Indent = 0) : MarkdownBlock;

public sealed record MarkdownQuote(IReadOnlyList<MarkdownBlock> Blocks, int Indent = 0) : MarkdownBlock;

public sealed record MarkdownHeading(int Level, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

public sealed record MarkdownListItem(int Depth, string Marker, IReadOnlyList<MarkdownInline> Inlines) : MarkdownBlock;

public sealed record MarkdownCodeBlock(string Code, int Indent = 0, string? Info = null) : MarkdownBlock;

public sealed record MarkdownTableRow(IReadOnlyList<IReadOnlyList<MarkdownInline>> Cells);

public sealed record MarkdownTable(IReadOnlyList<MarkdownTableRow> Rows, int Indent = 0) : MarkdownBlock;

public sealed record MarkdownRule : MarkdownBlock;

/// <summary>
/// The Markdown that notes and AI answers use, as blocks the viewer can draw with plain text controls; WinUI has no control for it.
/// </summary>
public static class MarkdownParser
{
    public const int MaxInlineLength = 20_000;

    public const int MaxNesting = 12;

    public const string Bullet = "•";

    public const string OpenTask = "☐";

    public const string DoneTask = "☑";

    private const char NoBreakSpace = '\u00A0';

    /// <param name="markdown">The text; may be null or empty.</param>
    /// <returns>The blocks in reading order; empty for no text.</returns>
    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown) => string.IsNullOrWhiteSpace(markdown)
        ? []
        : ParseLines(markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'), nesting: 0);

    /// <summary>A block quote's lines are read by the same rules, so it can hold everything a document can.</summary>
    private static List<MarkdownBlock> ParseLines(string[] lines, int nesting)
    {
        var blocks = new List<MarkdownBlock>();
        var pending = new PendingText();
        var levels = new List<ListLevel>();
        bool afterBlank = false;

        // A line like a rule right below a quote is a rule: it can neither continue the quote's text nor the text below it.
        bool afterQuote = false;

        for (int i = 0; i < lines.Length; i++)
        {
            var line = ExpandTabs(lines[i]);
            int indent = CountIndent(line);
            var trimmed = line.Trim();
            bool quoteAbove = afterQuote;
            afterQuote = false;

            if (trimmed.Length == 0)
            {
                Flush(blocks, pending);
                afterBlank = true;
                continue;
            }

            if (TryReadFence(trimmed, out char fenceChar, out int fenceLength))
            {
                Flush(blocks, pending);
                var code = new StringBuilder();
                bool first = true;
                for (i++; i < lines.Length; i++)
                {
                    var codeLine = ExpandTabs(lines[i]);
                    if (IsClosingFence(codeLine.Trim(), fenceChar, fenceLength))
                    {
                        break;
                    }

                    if (!first)
                    {
                        code.Append('\n');
                    }

                    first = false;

                    // The fence's own indentation is not part of the code.
                    code.Append(codeLine, Math.Min(indent, CountIndent(codeLine)), codeLine.Length - Math.Min(indent, CountIndent(codeLine)));
                }

                // The fence's info string names the code's language: "```csharp", or "``` js title=x" (its first word).
                var info = trimmed[fenceLength..].Trim();
                blocks.Add(new MarkdownCodeBlock(code.ToString(), levels.Count > 0 && indent >= levels[^1].ContentIndent ? levels.Count : 0, info.Length > 0 ? info : null));
                afterBlank = false;
                continue;
            }

            if (trimmed.StartsWith("<!--", StringComparison.Ordinal))
            {
                // A comment is the author's note to themselves: skipped up to its end, wherever that is.
                Flush(blocks, pending);
                while (i < lines.Length && !lines[i].Contains("-->", StringComparison.Ordinal))
                {
                    i++;
                }

                continue;
            }

            if (indent <= 3 && TryReadHeading(trimmed, out int level, out var headingText))
            {
                Flush(blocks, pending);
                levels.Clear();
                blocks.Add(new MarkdownHeading(level, ParseInline(headingText)));
                afterBlank = false;
                continue;
            }

            // Among other text it is a line of that text, such as a table's border.
            bool ruleLike = indent <= 3 && IsRule(trimmed);
            if (ruleLike && (quoteAbove || !RuleTouchesText(lines, i, pending.Kind)))
            {
                Flush(blocks, pending);
                levels.Clear();
                blocks.Add(new MarkdownRule());
                afterBlank = false;
                continue;
            }

            // Indented as far as the open item's text, a block belongs to that item and the list goes on after it.
            bool inItem = levels.Count > 0 && indent >= levels[^1].ContentIndent;

            if (trimmed[0] == '|' && i + 1 < lines.Length && IsTableSeparator(lines[i + 1].Trim()))
            {
                Flush(blocks, pending);
                if (!inItem)
                {
                    levels.Clear();
                }

                var rows = new List<MarkdownTableRow> { ReadTableRow(trimmed) };
                for (i += 2; i < lines.Length && lines[i].TrimStart().StartsWith('|'); i++)
                {
                    rows.Add(ReadTableRow(lines[i].Trim()));
                }

                // The loop stopped on the first line that is not a row: look at it again.
                i--;
                blocks.Add(new MarkdownTable(rows, inItem ? levels.Count : 0));
                afterBlank = false;
                continue;
            }

            // Read in one go and parsed as Markdown of its own.
            int quoteBase = inItem ? levels[^1].ContentIndent : 0;
            if (trimmed[0] == '>' && indent - quoteBase <= 3 && nesting < MaxNesting)
            {
                Flush(blocks, pending);
                var quoted = new List<string>();
                i = ReadQuote(lines, i, quoteBase, quoted);
                if (!inItem)
                {
                    levels.Clear();
                }

                // A quote of nothing but blank lines has nothing to draw, and a renderer would show its bar alone.
                var quoteBlocks = ParseLines([.. quoted], nesting + 1);
                if (quoteBlocks.Count > 0)
                {
                    blocks.Add(new MarkdownQuote(quoteBlocks, inItem ? levels.Count : 0));
                }

                afterBlank = false;
                afterQuote = true;
                continue;
            }

            // Only "1." starts a list in the middle of a paragraph: a line that happens to begin with "2026. " stays prose.
            if (!ruleLike && TryReadListItem(trimmed, out var marker, out int markerWidth, out var itemText) &&
                (afterBlank || pending.Kind is not PendingKind.Paragraph || !char.IsAsciiDigit(marker[0]) || marker == "1."))
            {
                Flush(blocks, pending);

                // Closes the levels this item is left of; it is then a sibling, or opens a deeper level.
                while (levels.Count > 0 && levels[^1].Indent > indent)
                {
                    levels.RemoveAt(levels.Count - 1);
                }

                var listLevel = new ListLevel(indent, indent + markerWidth);
                if (levels.Count > 0 && indent < levels[^1].ContentIndent)
                {
                    levels[^1] = listLevel;
                }
                else
                {
                    levels.Add(listLevel);
                }

                pending.Start(PendingKind.ListItem, itemText, depth: levels.Count - 1, marker: marker);
                afterBlank = false;
                continue;
            }

            // Keeps its indentation past that of its block.
            if (pending.Kind != PendingKind.None && !afterBlank)
            {
                int blockIndent = pending.Kind == PendingKind.ListItem || (pending.Kind == PendingKind.Paragraph && pending.Depth > 0)
                    ? levels.Count > 0 ? levels[^1].ContentIndent : 0
                    : 0;
                pending.Text.Append('\n').Append(LaidOutLine(lines[i], indent, blockIndent));
            }
            else if (afterBlank && levels.Count > 0 && indent >= levels[^1].ContentIndent)
            {
                // A further paragraph of the list item above: drawn under that item's text.
                Flush(blocks, pending);
                pending.Start(PendingKind.Paragraph, LaidOutLine(lines[i], indent, levels[^1].ContentIndent), depth: levels.Count);
            }
            else
            {
                Flush(blocks, pending);
                levels.Clear();
                pending.Start(PendingKind.Paragraph, LaidOutLine(lines[i], indent, 0));
            }

            afterBlank = false;
        }

        Flush(blocks, pending);
        return blocks;
    }

    public static IReadOnlyList<MarkdownInline> ParseInline(string? text)
    {
        var output = new List<MarkdownInline>();
        if (string.IsNullOrEmpty(text))
        {
            return output;
        }

        if (text.Length > MaxInlineLength)
        {
            output.Add(new MarkdownInline(text));
            return output;
        }

        ParseInline(text.AsSpan(), MarkdownStyle.None, null, output, 0);
        return output;
    }

    public static string ToPlainText(IReadOnlyList<MarkdownInline> inlines) =>
        inlines.Count == 1 ? inlines[0].Text : string.Concat(inlines.Select(i => i.Text));

    private static void Flush(List<MarkdownBlock> blocks, PendingText pending)
    {
        if (pending.Kind == PendingKind.None)
        {
            return;
        }

        var inlines = ParseInline(pending.Text.ToString());
        blocks.Add(pending.Kind switch
        {
            PendingKind.ListItem => new MarkdownListItem(pending.Depth, pending.Marker, inlines),
            _ => new MarkdownParagraph(inlines, pending.Depth),
        });
        pending.Reset();
    }

    public static IReadOnlyList<MarkdownBlock> SplitTables(MarkdownCodeBlock block)
    {
        var lines = block.Code.Split('\n');
        List<MarkdownBlock>? pieces = null;
        int codeStart = 0;
        for (int i = 0; i + 1 < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.Length == 0 || trimmed[0] != '|' || !IsTableSeparator(lines[i + 1].Trim()))
            {
                continue;
            }

            pieces ??= [];
            AddCodePiece(pieces, block, lines, codeStart, i);
            var rows = new List<MarkdownTableRow> { ReadTableRow(trimmed) };
            int end = i + 2;
            for (; end < lines.Length && lines[end].TrimStart().StartsWith('|'); end++)
            {
                rows.Add(ReadTableRow(lines[end].Trim()));
            }

            pieces.Add(new MarkdownTable(rows, block.Indent));
            codeStart = end;

            // The loop's own step moves to the first line after the table.
            i = end - 1;
        }

        if (pieces is null)
        {
            return [block];
        }

        AddCodePiece(pieces, block, lines, codeStart, lines.Length);
        return pieces;
    }

    private static void AddCodePiece(List<MarkdownBlock> pieces, MarkdownCodeBlock block, string[] lines, int start, int end)
    {
        // Only the sides that touch a table lose their blank lines: the block's own first and last lines are the author's.
        if (start > 0)
        {
            while (start < end && string.IsNullOrWhiteSpace(lines[start]))
            {
                start++;
            }
        }

        if (end < lines.Length)
        {
            while (end > start && string.IsNullOrWhiteSpace(lines[end - 1]))
            {
                end--;
            }
        }

        if (end > start)
        {
            pieces.Add(new MarkdownCodeBlock(string.Join('\n', lines, start, end - start), block.Indent, block.Info));
        }
    }

    private static string ExpandTabs(string line)
    {
        if (!line.Contains('\t'))
        {
            return line;
        }

        var builder = new StringBuilder(line.Length + 8);
        foreach (char c in line)
        {
            if (c == '\t')
            {
                builder.Append(' ', 4 - (builder.Length % 4));
            }
            else
            {
                builder.Append(c);
            }
        }

        return builder.ToString();
    }

    private static int CountIndent(string line)
    {
        int count = 0;
        while (count < line.Length && line[count] == ' ')
        {
            count++;
        }

        return count;
    }

    private static string LaidOutLine(string raw, int indent, int blockIndent)
    {
        // At the top level the indentation stays as typed. In a list item only what is right of the item's text counts.
        if (blockIndent <= 0)
        {
            return raw.TrimEnd();
        }

        var text = raw.Trim();
        int extra = indent - blockIndent;
        return extra > 0 ? new string(' ', extra) + text : text;
    }

    private static int ReadQuote(string[] lines, int first, int quoteBase, List<string> quoted)
    {
        int last = first;

        // Text can go on without the quote's mark in the next line; a heading, a table, code cannot.
        bool textOpen = false;
        bool inFence = false;
        char fenceChar = '\0';
        int fenceLength = 0;
        for (int i = first; i < lines.Length; i++)
        {
            var line = ExpandTabs(lines[i]);
            int indent = CountIndent(line);
            var trimmed = line.Trim();
            if (trimmed.Length > 0 && trimmed[0] == '>' && indent >= quoteBase && indent - quoteBase <= 3)
            {
                var content = StripQuoteMark(lines[i]);
                var inner = ExpandTabs(content).Trim();
                if (inFence)
                {
                    inFence = !IsClosingFence(inner, fenceChar, fenceLength);
                    textOpen = false;
                }
                else if (inner.Length == 0)
                {
                    textOpen = false;
                }
                else if (TryReadFence(inner, out fenceChar, out fenceLength))
                {
                    inFence = true;
                    textOpen = false;
                }
                else
                {
                    textOpen = inner[0] != '|' && !IsRule(inner) && !TryReadHeading(inner, out _, out _);
                }

                quoted.Add(content);
                last = i;
                continue;
            }

            if (textOpen && trimmed.Length > 0 && ContinuesParagraph(lines, i))
            {
                quoted.Add(DropColumns(lines[i], quoteBase));
                last = i;
                continue;
            }

            break;
        }

        return last;
    }

    private static string StripQuoteMark(string raw)
    {
        int start = 0;
        while (start < raw.Length && raw[start] is ' ' or '\t')
        {
            start++;
        }

        // The caller saw the mark here; one blank or tab after it belongs to the mark.
        start++;
        if (start < raw.Length && raw[start] is ' ' or '\t')
        {
            start++;
        }

        return start >= raw.Length ? string.Empty : raw[start..];
    }

    private static string DropColumns(string raw, int columns)
    {
        int column = 0;
        int index = 0;
        while (index < raw.Length && column < columns && raw[index] is ' ' or '\t')
        {
            column = raw[index] == '\t' ? column + 4 - (column % 4) : column + 1;
            index++;
        }

        return index == 0 ? raw : raw[index..];
    }

    /// <summary>
    /// Whether a line goes on a paragraph above it rather than ending it: a line of plain text (IsPlainTextLine), or a numbered
    /// item other than 1., which cannot interrupt a paragraph (CommonMark's rule: a wrapped line that begins with "2026.
    /// </summary>
    private static bool ContinuesParagraph(string[] lines, int index)
    {
        var trimmed = ExpandTabs(lines[index]).Trim();
        if (trimmed.Length > 0 && char.IsAsciiDigit(trimmed[0]) && TryReadListItem(trimmed, out var marker, out _, out _))
        {
            return marker != "1.";
        }

        return IsPlainTextLine(lines, index);
    }

    /// <summary>Then it is a line of that text, not a rule.</summary>
    private static bool RuleTouchesText(string[] lines, int index, PendingKind pending) => pending switch
    {
        PendingKind.Paragraph => true,
        PendingKind.None => index + 1 < lines.Length && IsPlainTextLine(lines, index + 1),
        _ => false,
    };

    private static bool IsPlainTextLine(string[] lines, int index)
    {
        var line = ExpandTabs(lines[index]);
        var trimmed = line.Trim();
        if (trimmed.Length == 0 || TryReadFence(trimmed, out _, out _) || trimmed.StartsWith("<!--", StringComparison.Ordinal) ||
            TryReadListItem(trimmed, out _, out _, out _) ||
            (trimmed[0] == '|' && index + 1 < lines.Length && IsTableSeparator(lines[index + 1].Trim())))
        {
            return false;
        }

        // Headings, rules and quotes start blocks only up to three blanks in, as the parser reads them.
        return CountIndent(line) > 3 || !(TryReadHeading(trimmed, out _, out _) || IsRule(trimmed) || trimmed[0] == '>');
    }

    private static bool TryReadFence(string trimmed, out char fenceChar, out int fenceLength)
    {
        fenceChar = trimmed[0];
        fenceLength = 0;
        if (fenceChar is not ('`' or '~'))
        {
            return false;
        }

        while (fenceLength < trimmed.Length && trimmed[fenceLength] == fenceChar)
        {
            fenceLength++;
        }

        // A backtick fence's info text holds no backtick: otherwise the line is inline code, such as ```x```.
        return fenceLength >= 3 && (fenceChar != '`' || trimmed.IndexOf('`', fenceLength) < 0);
    }

    private static bool IsClosingFence(string trimmed, char fenceChar, int fenceLength)
    {
        if (trimmed.Length < fenceLength)
        {
            return false;
        }

        foreach (char c in trimmed)
        {
            if (c != fenceChar)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryReadHeading(string trimmed, out int level, out string text)
    {
        level = 0;
        text = string.Empty;
        while (level < trimmed.Length && trimmed[level] == '#')
        {
            level++;
        }

        // "#tag" is text: the marks need a blank after them (or nothing at all).
        if (level is 0 or > 6 || (level < trimmed.Length && trimmed[level] != ' '))
        {
            return false;
        }

        var rest = trimmed.AsSpan(level).Trim();
        var withoutClosing = rest.TrimEnd('#');
        if (withoutClosing.Length < rest.Length && (withoutClosing.IsEmpty || withoutClosing[^1] == ' '))
        {
            rest = withoutClosing.TrimEnd();
        }

        text = rest.ToString();
        return true;
    }

    private static bool IsRule(string trimmed)
    {
        char mark = trimmed[0];
        if (mark is not ('-' or '*' or '_'))
        {
            return false;
        }

        int count = 0;
        foreach (char c in trimmed)
        {
            if (c == mark)
            {
                count++;
            }
            else if (c != ' ')
            {
                return false;
            }
        }

        return count >= 3;
    }

    private static bool IsTableSeparator(string trimmed)
    {
        if (trimmed.Length < 3 || trimmed[0] != '|' || !trimmed.Contains('-'))
        {
            return false;
        }

        foreach (char c in trimmed)
        {
            if (c is not ('|' or '-' or ':' or ' '))
            {
                return false;
            }
        }

        return true;
    }

    private static MarkdownTableRow ReadTableRow(string trimmed)
    {
        var cells = new List<IReadOnlyList<MarkdownInline>>();
        var cell = new StringBuilder();
        bool inCode = false;
        for (int i = 1; i < trimmed.Length; i++)
        {
            char c = trimmed[i];
            if (c == '\\' && i + 1 < trimmed.Length && trimmed[i + 1] == '|')
            {
                cell.Append('|');
                i++;
            }
            else if (c == '`')
            {
                inCode = !inCode;
                cell.Append(c);
            }
            else if (c == '|' && !inCode)
            {
                cells.Add(ParseInline(cell.ToString().Trim()));
                cell.Clear();
            }
            else
            {
                cell.Append(c);
            }
        }

        // Text after the last bar is a cell too; nothing after it is the usual closing bar.
        if (cell.ToString().Trim() is { Length: > 0 } last)
        {
            cells.Add(ParseInline(last));
        }

        return new MarkdownTableRow(cells);
    }

    private static bool TryReadListItem(string trimmed, out string marker, out int markerWidth, out string text)
    {
        marker = Bullet;
        markerWidth = 0;
        text = string.Empty;
        int end;
        if (trimmed[0] is '-' or '*' or '+')
        {
            end = 1;
        }
        else
        {
            end = 0;
            while (end < trimmed.Length && end < 9 && char.IsAsciiDigit(trimmed[end]))
            {
                end++;
            }

            if (end == 0 || end >= trimmed.Length || trimmed[end] is not ('.' or ')'))
            {
                return false;
            }

            marker = trimmed[..end] + ".";
            end++;
        }

        if (end >= trimmed.Length || trimmed[end] != ' ')
        {
            return false;
        }

        var rest = trimmed.AsSpan(end).TrimStart();
        if (rest.IsEmpty)
        {
            return false;
        }

        markerWidth = trimmed.Length - rest.Length;

        // GitHub's task items: the box replaces the bullet.
        if (rest.Length > 3 && rest[0] == '[' && rest[2] == ']' && rest[3] == ' ' && rest[1] is ' ' or 'x' or 'X')
        {
            marker = rest[1] == ' ' ? OpenTask : DoneTask;
            rest = rest[4..].TrimStart();
        }

        text = rest.ToString();
        return true;
    }

    private static void ParseInline(ReadOnlySpan<char> text, MarkdownStyle style, Uri? link, List<MarkdownInline> output, int nesting)
    {
        var buffer = new StringBuilder();

        // What did not find its end once does not look for it again, or a text of many open marks would take quadratic time.
        bool noBoldStar = false, noBoldUnderscore = false, noItalicStar = false, noItalicUnderscore = false, noStrike = false, noBracket = false;
        bool nested = nesting >= MaxNesting;

        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            switch (c)
            {
                case '\\' when i + 1 < text.Length && char.IsAsciiLetterOrDigit(text[i + 1]) is false && text[i + 1] < 128 && !char.IsWhiteSpace(text[i + 1]):
                    // A backslash before punctuation takes that character literally.
                    buffer.Append(text[i + 1]);
                    i += 2;
                    continue;

                case '`':
                {
                    int run = RunLength(text, i, '`');
                    int close = FindBacktickClose(text, i + run, run);
                    if (close < 0)
                    {
                        buffer.Append('`', run);
                        i += run;
                        continue;
                    }

                    FlushText(buffer, style, link, output);
                    Add(output, NormalizeCode(text[(i + run)..close]), style | MarkdownStyle.Code, link);
                    i = close + run;
                    continue;
                }

                case '!' when i + 1 < text.Length && text[i + 1] == '[' && !nested && !noBracket:
                case '[' when !nested && !noBracket:
                {
                    int open = c == '!' ? i + 1 : i;
                    if (TryReadLink(text, open, out int labelEnd, out int end, out var target, ref noBracket))
                    {
                        FlushText(buffer, style, link, output);
                        var label = text[(open + 1)..labelEnd];

                        // An image is shown as its description; inside a link, the outer link wins (links do not nest).
                        if (c == '!' && label.IsEmpty)
                        {
                            Add(output, "image", style, link ?? target);
                        }
                        else
                        {
                            ParseInline(label, style, link ?? target, output, nesting + 1);
                        }

                        i = end;
                        continue;
                    }

                    break;
                }

                case '<':
                {
                    int close = text[i..].IndexOf('>');
                    if (close > 1)
                    {
                        var inside = text.Slice(i + 1, close - 1);
                        if (TryCreateHttpUri(inside, out var auto))
                        {
                            FlushText(buffer, style, link, output);
                            Add(output, inside.ToString(), style, link ?? auto);
                            i += close + 1;
                            continue;
                        }

                        if (inside.Equals("br", StringComparison.OrdinalIgnoreCase) || inside.Equals("br/", StringComparison.OrdinalIgnoreCase) || inside.Equals("br /", StringComparison.OrdinalIgnoreCase))
                        {
                            buffer.Append('\n');
                            i += close + 1;
                            continue;
                        }
                    }

                    break;
                }

                case 'h' when link is null && IsBareUrlStart(text, i):
                {
                    int end = FindBareUrlEnd(text, i);
                    if (TryCreateHttpUri(text[i..end], out var bare))
                    {
                        FlushText(buffer, style, link, output);
                        Add(output, text[i..end].ToString(), style, bare);
                        i = end;
                        continue;
                    }

                    break;
                }

                case '*' or '_' when !nested:
                {
                    int run = RunLength(text, i, c);
                    bool canOpen = i + run < text.Length && !char.IsWhiteSpace(text[i + run]) &&
                                   (c == '*' || i == 0 || !char.IsLetterOrDigit(text[i - 1]));
                    ref bool noBold = ref (c == '*' ? ref noBoldStar : ref noBoldUnderscore);
                    ref bool noItalic = ref (c == '*' ? ref noItalicStar : ref noItalicUnderscore);
                    if (canOpen && run >= 2 && !noBold)
                    {
                        int close = FindEmphasisClose(text, i + 2, c, 2, preferRunEnd: run >= 3);
                        if (close >= 0)
                        {
                            FlushText(buffer, style, link, output);
                            ParseInline(text[(i + 2)..close], style | MarkdownStyle.Bold, link, output, nesting + 1);
                            i = close + 2;
                            continue;
                        }

                        noBold = true;
                    }

                    if (canOpen && run is 1 or 3 && !noItalic)
                    {
                        int close = FindEmphasisClose(text, i + 1, c, 1, preferRunEnd: false);
                        if (close >= 0)
                        {
                            FlushText(buffer, style, link, output);
                            ParseInline(text[(i + 1)..close], style | MarkdownStyle.Italic, link, output, nesting + 1);
                            i = close + 1;
                            continue;
                        }

                        noItalic = true;
                    }

                    // Not emphasis: the marks are text.
                    buffer.Append(c, run);
                    i += run;
                    continue;
                }

                case '~' when !nested && !noStrike && i + 2 < text.Length && text[i + 1] == '~' && !char.IsWhiteSpace(text[i + 2]):
                {
                    int close = FindEmphasisClose(text, i + 2, '~', 2, preferRunEnd: false);
                    if (close >= 0)
                    {
                        FlushText(buffer, style, link, output);
                        ParseInline(text[(i + 2)..close], style | MarkdownStyle.Strikethrough, link, output, nesting + 1);
                        i = close + 2;
                        continue;
                    }

                    noStrike = true;
                    break;
                }

                case '&':
                {
                    if (TryReadEntity(text[i..], out char decoded, out int length))
                    {
                        buffer.Append(decoded);
                        i += length;
                        continue;
                    }

                    break;
                }
            }

            buffer.Append(c);
            i++;
        }

        FlushText(buffer, style, link, output);
    }

    private static void FlushText(StringBuilder buffer, MarkdownStyle style, Uri? link, List<MarkdownInline> output)
    {
        if (buffer.Length > 0)
        {
            Add(output, buffer.ToString(), style, link);
            buffer.Clear();
        }
    }

    private static void Add(List<MarkdownInline> output, string text, MarkdownStyle style, Uri? link)
    {
        if (text.Length == 0)
        {
            return;
        }

        if (output.Count > 0 && output[^1] is { } last && last.Style == style && last.Link?.OriginalString == link?.OriginalString)
        {
            output[^1] = last with { Text = last.Text + text };
        }
        else
        {
            output.Add(new MarkdownInline(text, style, link));
        }
    }

    private static int RunLength(ReadOnlySpan<char> text, int start, char mark)
    {
        int end = start;
        while (end < text.Length && text[end] == mark)
        {
            end++;
        }

        return end - start;
    }

    /// <returns>The closing run's start, or -1.</returns>
    private static int FindBacktickClose(ReadOnlySpan<char> text, int from, int length)
    {
        for (int i = from; i < text.Length; i++)
        {
            if (text[i] != '`')
            {
                continue;
            }

            int run = RunLength(text, i, '`');
            if (run == length)
            {
                return i;
            }

            i += run - 1;
        }

        return -1;
    }

    private static string NormalizeCode(ReadOnlySpan<char> content)
    {
        var code = content.ToString().Replace('\n', ' ');
        return code.Length > 2 && code[0] == ' ' && code[^1] == ' ' && code.AsSpan().Trim().Length > 0 ? code[1..^1] : code;
    }

    /// <returns>The closing mark's start, or -1.</returns>
    private static int FindEmphasisClose(ReadOnlySpan<char> text, int from, char mark, int length, bool preferRunEnd)
    {
        for (int i = from; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\')
            {
                i++;
                continue;
            }

            if (c == '`')
            {
                int codeRun = RunLength(text, i, '`');
                int codeClose = FindBacktickClose(text, i + codeRun, codeRun);
                i = codeClose < 0 ? i + codeRun - 1 : codeClose + codeRun - 1;
                continue;
            }

            if (c != mark)
            {
                continue;
            }

            int run = RunLength(text, i, mark);

            // A closing mark follows text, and an underscore does not close in the middle of a word.
            bool canClose = i > from && !char.IsWhiteSpace(text[i - 1]) &&
                            (mark != '_' || i + run >= text.Length || !char.IsLetterOrDigit(text[i + run]));
            if (canClose && (length == 1 ? run is 1 or 3 : run >= 2))
            {
                // Italic takes the last mark of a run of three (the first two close a bold inside).
                return length == 1 ? i + run - 1 : preferRunEnd ? i + run - 2 : i;
            }

            i += run - 1;
        }

        return -1;
    }

    /// <param name="target">Null for anything but http and https, which leaves the label plain text.</param>
    private static bool TryReadLink(ReadOnlySpan<char> text, int open, out int labelEnd, out int end, out Uri? target, ref bool noBracket)
    {
        labelEnd = end = -1;
        target = null;
        int depth = 0;
        int close = -1;
        for (int i = open; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\')
            {
                i++;
            }
            else if (c == '[')
            {
                depth++;
            }
            else if (c == ']' && --depth == 0)
            {
                close = i;
                break;
            }
        }

        if (close < 0)
        {
            noBracket = true;
            return false;
        }

        if (close + 1 >= text.Length || text[close + 1] != '(')
        {
            return false;
        }

        // The address ends at the bracket that balances the opening one; a title in quotes may follow the address.
        int parens = 0;
        int addressEnd = -1;
        for (int i = close + 1; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\\')
            {
                i++;
            }
            else if (c == '(')
            {
                parens++;
            }
            else if (c == ')' && --parens == 0)
            {
                addressEnd = i;
                break;
            }
            else if (c == '\n')
            {
                break;
            }
        }

        if (addressEnd < 0)
        {
            return false;
        }

        var address = text[(close + 2)..addressEnd].Trim();
        int blank = address.IndexOf(' ');
        if (blank > 0)
        {
            address = address[..blank];
        }

        if (address.Length > 1 && address[0] == '<' && address[^1] == '>')
        {
            address = address[1..^1];
        }

        TryCreateHttpUri(address, out target);
        labelEnd = close;
        end = addressEnd + 1;
        return true;
    }

    private static bool TryCreateHttpUri(ReadOnlySpan<char> text, out Uri? uri)
    {
        uri = null;
        if (text.Length is < 8 or > 2048 || text.IndexOfAny(' ', '\n', '"') >= 0 ||
            !(text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return Uri.TryCreate(text.ToString(), UriKind.Absolute, out uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
    }

    private static bool IsBareUrlStart(ReadOnlySpan<char> text, int index)
    {
        if (index > 0 && (char.IsLetterOrDigit(text[index - 1]) || text[index - 1] is '/' or '.' or '_' or '-'))
        {
            return false;
        }

        var rest = text[index..];
        return rest.StartsWith("https://", StringComparison.Ordinal) || rest.StartsWith("http://", StringComparison.Ordinal);
    }

    private static int FindBareUrlEnd(ReadOnlySpan<char> text, int start)
    {
        int end = start;
        while (end < text.Length && !char.IsWhiteSpace(text[end]) && text[end] is not ('<' or '>' or '`' or '|'))
        {
            end++;
        }

        while (end > start)
        {
            char last = text[end - 1];
            if (last is '.' or ',' or ';' or ':' or '!' or '?' or '\'' or '"' or '*' or '_')
            {
                end--;
            }
            else if (last == ')' && text[start..end].Count('(') < text[start..end].Count(')'))
            {
                end--;
            }
            else
            {
                break;
            }
        }

        return end;
    }

    private static bool TryReadEntity(ReadOnlySpan<char> text, out char decoded, out int length)
    {
        ReadOnlySpan<(string Name, char Value)> entities =
        [
            ("&amp;", '&'), ("&lt;", '<'), ("&gt;", '>'), ("&quot;", '"'), ("&#39;", '\''), ("&apos;", '\''), ("&nbsp;", NoBreakSpace),
        ];
        foreach (var (name, value) in entities)
        {
            if (text.StartsWith(name, StringComparison.Ordinal))
            {
                decoded = value;
                length = name.Length;
                return true;
            }
        }

        decoded = '\0';
        length = 0;
        return false;
    }

    private enum PendingKind
    {
        None,

        Paragraph,

        ListItem,
    }

    private readonly record struct ListLevel(int Indent, int ContentIndent);

    private sealed class PendingText
    {
        public PendingKind Kind { get; private set; }

        public StringBuilder Text { get; } = new();

        public int Depth { get; private set; }

        public string Marker { get; private set; } = Bullet;

        public void Start(PendingKind kind, string text, int depth = 0, string marker = Bullet)
        {
            Kind = kind;
            Depth = depth;
            Marker = marker;
            Text.Clear().Append(text);
        }

        public void Reset()
        {
            Kind = PendingKind.None;
            Depth = 0;
            Marker = Bullet;
            Text.Clear();
        }
    }
}
