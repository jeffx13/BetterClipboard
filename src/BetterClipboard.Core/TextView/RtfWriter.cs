using System.Globalization;
using System.Text;
using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.TextView;

/// <summary>
/// Writes colored code, and Markdown drawn as a document, as one RTF text for WinUI's RichEditBox. The time it takes grows with the
/// text.
/// </summary>
public static class RtfWriter
{
    private const double TwipsPerDip = 15;

    private const double ParagraphGapDip = 8;

    private const double IndentDip = 18;

    private const double MarkerDip = 16;

    /// <summary>On the wide side, so that a column is never too narrow for its text.</summary>
    private const double CharWidthEm = 0.6;

    internal const int ColumnGapChars = 2;

    internal const int MinColumnChars = 6;

    private const int MaxTabStops = 32;

    private const double RowGapDip = 4;

    /// <summary>The share of the width a fitted table leaves free: a line that is a hair too long wraps.</summary>
    private const double FitMargin = 0.01;

    /// <summary>
    /// The letters of a link carry its number as the size from which they would be kerned, in half points: a text box gives it back
    /// for any letter, and it changes nothing on the screen, as no text gets that large.
    /// </summary>
    private const int FirstLinkKerning = 200;

    public static string Code(string text, IReadOnlyList<SyntaxToken> tokens, SyntaxPalette palette, TextViewStyle style, CancellationToken cancellationToken = default)
    {
        var rtf = new RtfBuilder(palette, style, text.Length + (tokens.Count * 6) + 512);
        rtf.Raw($@"\pard\f1\fs{HalfPoints(style.CodeSize)}\cf{rtf.ColorIndex(palette.Text)} ");
        rtf.Colored(text, 0, text.Length, tokens, palette.Text, cancellationToken);
        return rtf.Finish();
    }

    /// <summary>The place in the list of links that a letter belongs to; -1 when it is part of none.</summary>
    /// <param name="kerning">What the text box says of the letter, in points.</param>
    public static int LinkOf(double kerning) => Math.Max(-1, (int)Math.Round(kerning * 2) - FirstLinkKerning);

    /// <summary>RichEdit draws no bar beside a paragraph, so a quote shows by its indentation, its color and italics.</summary>
    /// <param name="links">Gets the addresses of the links, for <see cref="LinkOf"/>.</param>
    public static string Markdown(IReadOnlyList<MarkdownBlock> blocks, Func<MarkdownCodeBlock, IReadOnlyList<SyntaxToken>> codeTokens, SyntaxPalette palette, TextViewStyle style, IList<Uri> links, CancellationToken cancellationToken = default)
    {
        var rtf = new RtfBuilder(palette, style, 4096) { Links = links };
        bool first = true;
        WriteBlocks(rtf, blocks, offset: 0, quoted: false, codeTokens, palette, style, ref first, cancellationToken);
        return rtf.Finish();
    }

    private static void WriteBlocks(RtfBuilder rtf, IReadOnlyList<MarkdownBlock> blocks, int offset, bool quoted, Func<MarkdownCodeBlock, IReadOnlyList<SyntaxToken>> codeTokens, SyntaxPalette palette, TextViewStyle style, ref bool first, CancellationToken cancellationToken)
    {
        int prose = HalfPoints(style.ProseSize);
        int textColor = rtf.ColorIndex(quoted ? palette.Secondary : palette.Prose);
        int gap = Twips(ParagraphGapDip);

        // Ended with its block: a new paragraph resets the layout, not the characters' style.
        string italic = quoted ? @"\i" : string.Empty;
        string upright = quoted ? @"\i0" : string.Empty;
        foreach (var block in blocks)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (block is MarkdownQuote quote)
            {
                // Its blocks one level right of the quote's own place (a quote inside a list item sits under the item's text).
                WriteBlocks(rtf, quote.Blocks, offset + quote.Indent + 1, quoted: true, codeTokens, palette, style, ref first, cancellationToken);
                continue;
            }

            bool firstOfDocument = first;
            if (!first)
            {
                rtf.Raw("\\par\n");
            }

            first = false;
            switch (block)
            {
                case MarkdownHeading heading:
                {
                    // Larger and bold, with room above it: a heading belongs to what follows it.
                    double factor = heading.Level switch { 1 => 1.5, 2 => 1.3, 3 => 1.15, _ => 1.0 };
                    rtf.Raw($@"\pard{LeftIndent(offset)}\sb{(firstOfDocument ? 0 : Twips(6))}\sa{Twips(4)}\f0\fs{HalfPoints(style.ProseSize * factor)}\cf{textColor}\b ");
                    rtf.Inlines(heading.Inlines);
                    rtf.Raw(@"\b0");
                    break;
                }

                case MarkdownListItem item:
                {
                    // A hanging indent: the marker in its own column, wrapped lines under the item's text.
                    double marker = MarkerWidth(item.Marker, style);
                    int left = Twips(((item.Depth + offset) * IndentDip) + marker);
                    rtf.Raw($@"\pard\fi-{Twips(marker)}\li{left}\tx{left}\sa{Twips(3)}\f0\fs{prose}\cf{textColor}{italic} ");
                    if (item.Marker is MarkdownParser.OpenTask or MarkdownParser.DoneTask)
                    {
                        rtf.Raw(@"{\f2 ");
                        rtf.Text(item.Marker);
                        rtf.Raw("}");
                    }
                    else
                    {
                        rtf.Text(item.Marker);
                    }

                    rtf.Raw(@"\tab ");
                    rtf.Inlines(item.Inlines);
                    rtf.Raw(upright);
                    break;
                }

                case MarkdownCodeBlock code:
                    WriteCodeBlock(rtf, code, codeTokens(code), palette, style, gap, offset, cancellationToken);
                    break;

                case MarkdownTable table:
                    WriteTable(rtf, table, palette, style, gap, offset, quoted);
                    break;

                case MarkdownRule:
                    rtf.Raw($@"\pard{LeftIndent(offset)}\sa{gap}\f0\fs{prose}\cf{rtf.ColorIndex(palette.Secondary)} ");
                    rtf.Text(new string('─', 32));
                    break;

                case MarkdownParagraph paragraph:
                    rtf.Raw($@"\pard\li{Twips((paragraph.Indent + offset) * IndentDip)}\sa{gap}\f0\fs{prose}\cf{textColor}{italic} ");
                    rtf.Inlines(paragraph.Inlines);
                    rtf.Raw(upright);
                    break;
            }
        }
    }

    /// <summary>Room for the marker and one character after it, so that the text never touches a number.</summary>
    private static double MarkerWidth(string marker, TextViewStyle style) =>
        marker is MarkdownParser.Bullet or MarkdownParser.OpenTask or MarkdownParser.DoneTask
            ? MarkerDip
            : Math.Max(MarkerDip, (marker.Length + 1) * CharWidthEm * style.ProseSize);

    private static string LeftIndent(int levels) => levels > 0 ? $@"\li{Twips(levels * IndentDip)}" : string.Empty;

    private static void WriteCodeBlock(RtfBuilder rtf, MarkdownCodeBlock code, IReadOnlyList<SyntaxToken> tokens, SyntaxPalette palette, TextViewStyle style, int gap, int offset, CancellationToken cancellationToken)
    {
        int background = rtf.ColorIndex(palette.CodeBackground);
        rtf.Raw($@"\pard\li{Twips(((code.Indent + offset) * IndentDip) + 6)}\sa0\f1\fs{HalfPoints(style.CodeSize)}\cf{rtf.ColorIndex(palette.Text)} ");
        int lineStart = 0;
        int tokenIndex = 0;
        while (true)
        {
            int lineEnd = code.Code.IndexOf('\n', lineStart);
            bool lastLine = lineEnd < 0;
            if (lastLine)
            {
                lineEnd = code.Code.Length;
                rtf.Raw($@"\sa{gap}");
            }

            // The tokens of this line: the colored writer takes them relative to the code, and skips those past the line.
            while (tokenIndex < tokens.Count && tokens[tokenIndex].End <= lineStart)
            {
                tokenIndex++;
            }

            if (lineEnd > lineStart)
            {
                rtf.Raw($@"{{\highlight{background} ");
                rtf.Colored(code.Code, lineStart, lineEnd, tokens, palette.Text, cancellationToken, tokenIndex);
                rtf.Raw("}");
            }

            if (lastLine)
            {
                return;
            }

            rtf.Raw("\\par\n");
            lineStart = lineEnd + 1;
        }
    }

    /// <summary>
    /// Columns as wide as their widest cell while the table fits; else the widest ones are cut and their cells wrap inside their
    /// own column.
    /// </summary>
    private static void WriteTable(RtfBuilder rtf, MarkdownTable table, SyntaxPalette palette, TextViewStyle style, int gap, int offset, bool quoted)
    {
        // A tab would jump to the next column.
        var rows = table.Rows.Select(row => row.Cells.Select(cell => MarkdownParser.ToPlainText(cell).Replace('\t', ' ')).ToArray()).ToArray();
        int columns = rows.Length == 0 ? 0 : rows.Max(row => row.Length);
        if (columns == 0)
        {
            return;
        }

        // Each column's natural width is its widest line; a column of empty cells keeps one character, so the rule shows it.
        var natural = new int[columns];
        foreach (var row in rows)
        {
            for (int c = 0; c < row.Length; c++)
            {
                natural[c] = Math.Max(natural[c], WidestLine(row[c]));
            }
        }

        for (int c = 0; c < columns; c++)
        {
            natural[c] = Math.Max(1, natural[c]);
        }

        // Without a width lines do not wrap, so every column keeps its own.
        int levels = table.Indent + offset;
        double charDip = CodeCharWidth(style);
        int budget = style.TextWidth > 0
            ? (int)Math.Clamp(Math.Floor((style.TextWidth - (levels * IndentDip)) / (charDip * (1 + FitMargin))), 1, int.MaxValue)
            : int.MaxValue;
        var widths = FitColumns(natural, budget);
        var cells = WrapRows(rows, widths);
        if (!widths.SequenceEqual(natural))
        {
            // A cut table is laid out both ways, and drawn in whichever takes fewer lines.
            var dataFirst = FitColumnsToData(natural, DataWidths(rows, natural), budget);
            if (!dataFirst.SequenceEqual(widths))
            {
                var dataFirstCells = WrapRows(rows, dataFirst);
                if (Height(dataFirstCells) < Height(cells))
                {
                    widths = dataFirst;
                    cells = dataFirstCells;
                }
            }
        }

        // When cells wrap, a small gap after each row tells its lines from the next row's (the header has its rule).
        bool spaced = cells.Skip(1).Any(row => row.Any(lines => lines.Count > 1));
        bool tabs = columns - 1 <= MaxTabStops;

        string paragraph = $@"\pard{LeftIndent(levels)}{(tabs ? TabStops(widths, levels, charDip) : string.Empty)}";
        int textColor = rtf.ColorIndex(quoted ? palette.Secondary : palette.Prose);
        int ruleColor = rtf.ColorIndex(palette.Secondary);
        int size = HalfPoints(style.CodeSize);
        for (int r = 0; r < cells.Length; r++)
        {
            bool header = r == 0;
            bool lastRow = r == cells.Length - 1;
            int height = cells[r].Max(lines => lines.Count);
            var written = new int[columns];
            for (int line = 0; line < height; line++)
            {
                bool lastLine = line == height - 1;
                int after = header || !lastLine ? 0 : lastRow ? gap : spaced ? Twips(RowGapDip) : 0;
                rtf.Raw($@"{paragraph}\sa{after}\f1\fs{size}\cf{textColor}{(header ? @"\b" : string.Empty)} ");
                WriteTableLine(rtf, table.Rows[r], rows[r], written, cells[r], line, widths, tabs);
                if (!lastLine)
                {
                    rtf.Raw("\\par\n");
                }
            }

            if (header)
            {
                // The rule under the header ends a table of nothing else, so it carries the table's gap then.
                rtf.Raw($@"\b0\par" + "\n" + $@"{paragraph}\sa{(lastRow ? gap : 0)}\cf{ruleColor} ");
                rtf.Text(string.Join(tabs ? "\t" : new string(' ', ColumnGapChars), widths.Select(width => new string('─', width))));
            }

            if (!lastRow)
            {
                rtf.Raw("\\par\n");
            }
        }
    }

    /// <summary>All widths while they fit; else the widest columns are cut to one common width, the largest that fits.</summary>
    internal static int[] FitColumns(IReadOnlyList<int> natural, int budget)
    {
        long room = RoomFor(natural.Count, budget);
        return Total(natural) <= room ? [.. natural] : LevelWidths(Floors(natural), natural, room);
    }

    /// <summary>
    /// Headers may wrap, so that the data gets the room. Neither way is always the shorter one, so the one with fewer lines is
    /// taken.
    /// </summary>
    internal static int[] FitColumnsToData(IReadOnlyList<int> natural, IReadOnlyList<int> data, int budget)
    {
        if (data.Count != natural.Count)
        {
            throw new ArgumentException("A data width is needed for every column.", nameof(data));
        }

        long room = RoomFor(natural.Count, budget);
        if (Total(natural) <= room)
        {
            return [.. natural];
        }

        return Total(data) <= room ? LevelWidths(data, natural, room) : LevelWidths(Floors(data), data, room);
    }

    /// <returns>Below zero when not even the gaps fit.</returns>
    private static long RoomFor(int columns, int budget) => budget - ((long)ColumnGapChars * Math.Max(0, columns - 1));

    private static long Total(IReadOnlyList<int> widths)
    {
        long sum = 0;
        foreach (int width in widths)
        {
            sum += width;
        }

        return sum;
    }

    private static int[] Floors(IReadOnlyList<int> widths) => [.. widths.Select(width => Math.Min(width, MinColumnChars))];

    /// <summary>One common width between two bounds for each column, as large as fits; what is left goes to the columns from left to right.</summary>
    private static int[] LevelWidths(IReadOnlyList<int> lower, IReadOnlyList<int> upper, long room)
    {
        int count = lower.Count;
        if (count == 0)
        {
            return [];
        }

        // The sum grows with the level, so a binary search finds the highest level that fits.
        int low = 0;
        int high = upper.Max();
        while (low < high)
        {
            int level = low + ((high - low + 1) / 2);
            if (WidthsAt(level) <= room)
            {
                low = level;
            }
            else
            {
                high = level - 1;
            }
        }

        var widths = new int[count];
        long used = 0;
        for (int c = 0; c < count; c++)
        {
            widths[c] = WidthAt(c, low);
            used += widths[c];
        }

        // Fewer characters than columns are left, so one round is enough.
        for (int c = 0; c < count && used < room; c++)
        {
            if (widths[c] < upper[c])
            {
                widths[c]++;
                used++;
            }
        }

        return widths;

        int WidthAt(int column, int level) => Math.Max(lower[column], Math.Min(upper[column], level));

        long WidthsAt(int level)
        {
            long sum = 0;
            for (int c = 0; c < count; c++)
            {
                sum += WidthAt(c, level);
            }

            return sum;
        }
    }

    /// <returns>At least one line; none wider than the column, except a single character that is.</returns>
    internal static IReadOnlyList<string> WrapCell(string text, int width)
    {
        width = Math.Max(1, width);
        var lines = new List<string>();
        foreach (var part in text.Split('\n'))
        {
            string line = part.TrimEnd();
            if (CellWidth(line) <= width)
            {
                lines.Add(line);
                continue;
            }

            int start = 0;
            while (start < line.Length)
            {
                // The most characters, whole graphemes, that fit from the start, and the last blank among them.
                int end = start;
                int used = 0;
                int lastBlank = -1;
                while (end < line.Length)
                {
                    int length = StringInfo.GetNextTextElementLength(line, end);
                    int advance = ElementWidth(line, end, length);
                    if (used + advance > width)
                    {
                        break;
                    }

                    if (line[end] == ' ')
                    {
                        lastBlank = end;
                    }

                    used += advance;
                    end += length;
                }

                if (end >= line.Length)
                {
                    lines.Add(line[start..]);
                    break;
                }

                // At a blank, or else inside the word, but never inside a character.
                int stop = line[end] == ' ' ? end
                    : lastBlank > start ? lastBlank
                    : Math.Max(end, start + StringInfo.GetNextTextElementLength(line, start));
                lines.Add(line[start..stop].TrimEnd());
                start = stop;
                while (start < line.Length && line[start] == ' ')
                {
                    start++;
                }
            }
        }

        return lines;
    }

    /// <summary>Rather too wide: a column counted too narrow runs into the next one.</summary>
    internal static int CellWidth(string text)
    {
        int width = 0;
        for (int i = 0; i < text.Length;)
        {
            int length = StringInfo.GetNextTextElementLength(text, i);
            width += ElementWidth(text, i, length);
            i += length;
        }

        return width;
    }

    private static int ElementWidth(string text, int start, int length)
    {
        // A lone surrogate is drawn as a replacement box: one character.
        if (Rune.DecodeFromUtf16(text.AsSpan(start, length), out var rune, out _) != System.Buffers.OperationStatus.Done)
        {
            return 1;
        }

        if (Rune.GetUnicodeCategory(rune) is UnicodeCategory.Format or UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark)
        {
            return 0;
        }

        // A character followed by the emoji variation selector (⚠️, ❤️) is drawn as a color emoji.
        return IsWide(rune.Value) || text.AsSpan(start, length).Contains('\uFE0F') ? 2 : 1;
    }

    private static bool IsWide(int codePoint) => codePoint is
        (>= 0x1100 and <= 0x115F) // Hangul initial consonants
        or (>= 0x231A and <= 0x231B) or (>= 0x23E9 and <= 0x23F3) // ⌚⌛, ⏩–⏳
        or (>= 0x2600 and <= 0x27BF) // miscellaneous symbols and dingbats: ✅ ❌ ⚡ ✨
        or (>= 0x2B00 and <= 0x2BFF) // arrows and symbols: ⭐ ⬛ ⭕
        or (>= 0x2E80 and <= 0xA4CF) // CJK radicals, punctuation, kana, Bopomofo, CJK ideographs, Yi
        or (>= 0xA960 and <= 0xA97F) // Hangul Jamo extended
        or (>= 0xAC00 and <= 0xD7A3) // Hangul syllables
        or (>= 0xF900 and <= 0xFAFF) // CJK compatibility ideographs
        or (>= 0xFE10 and <= 0xFE19) or (>= 0xFE30 and <= 0xFE6F) // vertical and small CJK forms
        or (>= 0xFF00 and <= 0xFF60) or (>= 0xFFE0 and <= 0xFFE6) // fullwidth forms
        or (>= 0x1F000 and <= 0x1FAFF) // mahjong, cards, enclosed ideographs, emoji and pictographs
        or (>= 0x20000 and <= 0x3FFFD); // CJK ideographs beyond the BMP

    /// <summary>The widest line of the cells below the header, and at least its longest word, so that a header never breaks inside a word.</summary>
    private static int[] DataWidths(string[][] rows, IReadOnlyList<int> natural)
    {
        var data = new int[natural.Count];
        for (int c = 0; c < data.Length; c++)
        {
            int width = 0;
            if (c < rows[0].Length)
            {
                foreach (var word in rows[0][c].Split([' ', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    width = Math.Max(width, CellWidth(word));
                }
            }

            for (int r = 1; r < rows.Length; r++)
            {
                if (c < rows[r].Length)
                {
                    width = Math.Max(width, WidestLine(rows[r][c]));
                }
            }

            data[c] = Math.Clamp(width, 1, natural[c]);
        }

        return data;
    }

    private static IReadOnlyList<string>[][] WrapRows(string[][] rows, IReadOnlyList<int> widths) =>
        [.. rows.Select(row => Enumerable.Range(0, widths.Count).Select(c => WrapCell(c < row.Length ? row[c] : string.Empty, widths[c])).ToArray())];

    private static int Height(IReadOnlyList<string>[][] cells) => cells.Sum(row => row.Max(lines => lines.Count));

    private static int WidestLine(string cell)
    {
        int widest = 0;
        foreach (var line in cell.Split('\n'))
        {
            widest = Math.Max(widest, CellWidth(line.TrimEnd()));
        }

        return widest;
    }

    /// <summary>Nothing after the last piece with text, so that a copied line has no blanks at its end.</summary>
    /// <param name="written">How far the text of each cell is written.</param>
    private static void WriteTableLine(RtfBuilder rtf, MarkdownTableRow row, string[] texts, int[] written, IReadOnlyList<string>[] cells, int line, IReadOnlyList<int> widths, bool tabs)
    {
        int last = -1;
        for (int c = 0; c < cells.Length; c++)
        {
            if (line < cells[c].Count && cells[c][line].Length > 0)
            {
                last = c;
            }
        }

        for (int c = 0; c <= last; c++)
        {
            string piece = line < cells[c].Count ? cells[c][line] : string.Empty;
            if (c > 0 && tabs)
            {
                rtf.Text("\t");
            }

            if (piece.Length > 0)
            {
                // Wrapping leaves out only blanks, so the piece is the next one like it.
                int start = texts[c].IndexOf(piece, written[c], StringComparison.Ordinal);
                written[c] = start + piece.Length;
                int from = 0;
                foreach (var inline in row.Cells[c])
                {
                    int to = from + inline.Text.Length;
                    if (from < written[c] && to > start)
                    {
                        rtf.Inlines([new MarkdownInline(texts[c][Math.Max(from, start)..Math.Min(to, written[c])], Link: inline.Link)]);
                    }

                    from = to;
                }
            }

            if (!tabs && c < last)
            {
                rtf.Text(new string(' ', Math.Max(0, widths[c] - CellWidth(piece)) + ColumnGapChars));
            }
        }
    }

    private static string TabStops(IReadOnlyList<int> widths, int levels, double charDip)
    {
        var stops = new StringBuilder();
        double x = levels * IndentDip;
        for (int c = 0; c < widths.Count - 1; c++)
        {
            x += (widths[c] + ColumnGapChars) * charDip;
            stops.Append(CultureInfo.InvariantCulture, $@"\tx{Twips(x)}");
        }

        return stops.ToString();
    }

    /// <summary>The size as RTF rounds it, to half points.</summary>
    private static double CodeCharWidth(TextViewStyle style) =>
        HalfPoints(style.CodeSize) / 1.5 * (style.CodeAdvanceEm > 0 && double.IsFinite(style.CodeAdvanceEm) ? style.CodeAdvanceEm : CharWidthEm);

    private static int HalfPoints(double dips) => Math.Max(2, (int)Math.Round(dips * 1.5, MidpointRounding.AwayFromZero));

    private static int Twips(double dips) => (int)Math.Round(dips * TwipsPerDip, MidpointRounding.AwayFromZero);

    private sealed class RtfBuilder
    {
        private readonly List<uint> colors = [];

        private readonly StringBuilder body;

        private readonly TextViewStyle style;

        private readonly SyntaxPalette palette;

        public RtfBuilder(SyntaxPalette palette, TextViewStyle style, int capacity)
        {
            this.style = style;
            this.palette = palette;
            body = new StringBuilder(Math.Max(256, capacity));
            foreach (var color in new[]
                     {
                         palette.Text, palette.Comment, palette.Keyword, palette.Type, palette.Function, palette.String, palette.Number,
                         palette.Punctuation, palette.Preprocessor, palette.Variable, palette.Tag, palette.Entity, palette.Inserted,
                         palette.Deleted, palette.Prose, palette.Secondary, palette.Link, palette.CodeBackground,
                     })
            {
                if (!colors.Contains(color))
                {
                    colors.Add(color);
                }
            }
        }

        public IList<Uri> Links { private get; init; } = [];

        public int ColorIndex(uint color)
        {
            int index = colors.IndexOf(color);
            if (index < 0)
            {
                colors.Add(color);
                index = colors.Count - 1;
            }

            return index + 1;
        }

        public void Raw(string rtf) => body.Append(rtf);

        public void Text(string text) => AppendEscaped(text, 0, text.Length);

        public void Colored(string text, int start, int end, IReadOnlyList<SyntaxToken> tokens, uint defaultColor, CancellationToken cancellationToken, int firstToken = 0)
        {
            int current = ColorIndex(defaultColor);
            int position = start;
            for (int t = firstToken; t < tokens.Count && position < end; t++)
            {
                var token = tokens[t];
                if (token.End <= position)
                {
                    continue;
                }

                if (token.Start >= end)
                {
                    break;
                }

                if (token.Start > position)
                {
                    SetColor(ref current, ColorIndex(defaultColor));
                    AppendEscaped(text, position, token.Start);
                    position = token.Start;
                }

                int tokenEnd = Math.Min(token.End, end);
                SetColor(ref current, ColorIndex(palette.ColorOf(token.Kind)));
                AppendEscaped(text, position, tokenEnd);
                position = tokenEnd;
                if ((t & 0x3FFF) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                }
            }

            if (position < end)
            {
                SetColor(ref current, ColorIndex(defaultColor));
                AppendEscaped(text, position, end);
            }

            // Leave the default color current, so whatever follows starts from it.
            SetColor(ref current, ColorIndex(defaultColor));
        }

        private void SetColor(ref int current, int wanted)
        {
            if (current != wanted)
            {
                body.Append(@"\cf").Append(wanted.ToString(CultureInfo.InvariantCulture)).Append(' ');
                current = wanted;
            }
        }

        /// <summary>Each in a group of its own, so that its style ends with it.</summary>
        public void Inlines(IReadOnlyList<MarkdownInline> inlines)
        {
            foreach (var inline in inlines)
            {
                var controls = new StringBuilder();
                if (inline.Style.HasFlag(MarkdownStyle.Bold))
                {
                    controls.Append(@"\b");
                }

                if (inline.Style.HasFlag(MarkdownStyle.Italic))
                {
                    controls.Append(@"\i");
                }

                if (inline.Style.HasFlag(MarkdownStyle.Strikethrough))
                {
                    controls.Append(@"\strike");
                }

                if (inline.Style.HasFlag(MarkdownStyle.Code))
                {
                    controls.Append(@"\f1\fs").Append(HalfPoints(style.CodeSize).ToString(CultureInfo.InvariantCulture))
                        .Append(@"\highlight").Append(ColorIndex(palette.CodeBackground).ToString(CultureInfo.InvariantCulture));
                }

                if (inline.Link is { } link)
                {
                    // Uri calls two places on the same page equal.
                    if (Links.LastOrDefault()?.OriginalString != link.OriginalString)
                    {
                        Links.Add(link);
                    }

                    controls.Append(CultureInfo.InvariantCulture, $@"\ul\cf{ColorIndex(palette.Link)}\kerning{FirstLinkKerning + Links.Count - 1}");
                }

                if (controls.Length == 0)
                {
                    AppendEscaped(inline.Text, 0, inline.Text.Length, lineBreak: @"\line ");
                    continue;
                }

                body.Append('{').Append(controls).Append(' ');
                AppendEscaped(inline.Text, 0, inline.Text.Length, lineBreak: @"\line ");
                body.Append('}');
            }
        }

        public void AppendEscaped(string text, int start, int end, string lineBreak = "\\par\n")
        {
            int run = start;
            for (int i = start; i < end; i++)
            {
                char c = text[i];
                if (c is >= ' ' and <= '~' and not ('\\' or '{' or '}'))
                {
                    continue;
                }

                // Copy the plain run before this character in one go: most text is plain ASCII.
                if (i > run)
                {
                    body.Append(text, run, i - run);
                }

                run = i + 1;
                switch (c)
                {
                    case '\\' or '{' or '}':
                        body.Append('\\').Append(c);
                        break;
                    case '\t':
                        body.Append(@"\tab ");
                        break;
                    case '\n':
                        body.Append(lineBreak);
                        break;
                    case < ' ':
                        AppendUnicode((char)(0x2400 + c));
                        break;
                    case (char)0x7F:
                        AppendUnicode('\u2421');
                        break;
                    default:
                        AppendUnicode(c);
                        break;
                }
            }

            if (end > run)
            {
                body.Append(text, run, end - run);
            }
        }

        private void AppendUnicode(char c) =>
            body.Append(@"\u").Append(((short)c).ToString(CultureInfo.InvariantCulture)).Append('?');

        public string Finish()
        {
            var header = new StringBuilder(512 + body.Length);
            header.Append(@"{\rtf1\ansi\ansicpg1252\deff0\uc1{\fonttbl")
                .Append(@"{\f0\fnil\fcharset0 ").Append(FontName(style.ProseFont)).Append(";}")
                .Append(@"{\f1\fmodern\fcharset0 ").Append(FontName(style.CodeFont)).Append(";}")
                .Append(@"{\f2\fnil\fcharset0 Segoe UI Symbol;}}")
                .Append(@"{\colortbl ;");
            foreach (var color in colors)
            {
                header.Append(@"\red").Append(((color >> 16) & 0xFF).ToString(CultureInfo.InvariantCulture))
                    .Append(@"\green").Append(((color >> 8) & 0xFF).ToString(CultureInfo.InvariantCulture))
                    .Append(@"\blue").Append((color & 0xFF).ToString(CultureInfo.InvariantCulture)).Append(';');
            }

            header.Append("}\n").Append(body).Append('}');
            return header.ToString();
        }

        private static string FontName(string name) =>
            new(name.Where(c => c is not ('\\' or '{' or '}' or ';') && c >= ' ').ToArray());
    }
}
