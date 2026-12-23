using System.Globalization;
using System.Text;
using BetterClipboard.Core.TextView;

namespace BetterClipboard.Core.Tests;

public sealed class TableLayoutTests
{
    private static readonly TextViewStyle Unbounded = new("Cascadia Mono", "Cascadia Mono", 13, 13);

    private const string Roadmap =
        "| Phase | Goal | Computes option profit |\n|---|---|---|\n" +
        "| P0 | BC-TEST foundations: pick rule, offline trade replay, score, full cost table | No |\n" +
        "| P1 | BC-TEST live paper trading with the same rules | Yes |";

    public static TheoryData<int[], int, int[]> LevelCases => new()
    {
        { [5, 70, 22], 200, [5, 70, 22] },          // fits: natural widths
        { [5, 70, 22], 101, [5, 70, 22] },          // fits exactly (97 and two gaps of 2)
        { [5, 70, 22], int.MaxValue, [5, 70, 22] }, // no limit
        { [5, 70, 22], 80, [5, 49, 22] },           // the long column alone is cut
        { [5, 70, 60], 80, [5, 36, 35] },           // two long columns share the room; the odd character goes left
        { [3, 40], 12, [3, 7] },                    // a narrow column keeps its width
        { [30, 30, 30], 10, [6, 6, 6] },            // not even the floors fit: the floors, wider than the box
        { [1, 1, 1], 1, [1, 1, 1] },                // a budget below the gaps
        { [], 10, [] },                             // no columns
    };

    /// <summary>
    /// Columns narrower than one common width keep theirs, the wider ones are cut to it, what is left goes to the cut ones from the
    /// left, and none goes below 6.
    /// </summary>
    [Theory]
    [MemberData(nameof(LevelCases))]
    public void FitColumns_CutsTheWidestColumnsToOneLevel(int[] natural, int budget, int[] expected) =>
        Assert.Equal(expected, RtfWriter.FitColumns(natural, budget));

    [Fact]
    public void FitColumnsToData_WrapsHeadersBeforeData()
    {
        // "Computes option profit" (22) over values of 3, its longest header word 8: the room goes to the goals.
        Assert.Equal([5, 33, 8], RtfWriter.FitColumnsToData([5, 76, 22], [5, 76, 8], 50));

        // The data fits with room to spare: the header's column is raised toward its natural width.
        Assert.Equal([5, 30, 21], RtfWriter.FitColumnsToData([5, 76, 22], [5, 30, 8], 60));

        // A table that fits keeps its natural widths, and without a header wider than its data both layouts agree.
        Assert.Equal([5, 76, 22], RtfWriter.FitColumnsToData([5, 76, 22], [5, 76, 8], 200));
        Assert.Equal(RtfWriter.FitColumns([5, 70, 60], 80), RtfWriter.FitColumnsToData([5, 70, 60], [5, 70, 60], 80));
        Assert.Throws<ArgumentException>(() => RtfWriter.FitColumnsToData([5, 6], [5], 10));
    }

    [Fact]
    public void FitColumns_RandomTablesFitTheirBudget()
    {
        var random = new Random(20261121);
        for (int round = 0; round < 2000; round++)
        {
            int count = random.Next(1, 9);
            int[] natural = [.. Enumerable.Range(0, count).Select(_ => random.Next(1, 121))];
            int[] data = [.. natural.Select(width => random.Next(1, width + 1))];
            int budget = random.Next(1, 300);
            string label = $"natural [{string.Join(", ", natural)}], data [{string.Join(", ", data)}], budget {budget}";
            long gaps = RtfWriter.ColumnGapChars * (count - 1L);
            bool fits = natural.Sum() + gaps <= budget;
            bool floorsFit = natural.Sum(width => Math.Min(width, RtfWriter.MinColumnChars)) + gaps <= budget;

            var widths = RtfWriter.FitColumns(natural, budget);
            Assert.Equal(count, widths.Length);
            for (int c = 0; c < count; c++)
            {
                Assert.InRange(widths[c], Math.Min(natural[c], RtfWriter.MinColumnChars), natural[c]);
            }

            if (fits)
            {
                Assert.Equal(natural, widths);
            }
            else if (floorsFit)
            {
                Assert.True(widths.Sum() + gaps == budget, label);
                // A column one character above the level is made whole by the characters left over, so it may stand one above a
                // cut column that got none of them.
                var cut = Enumerable.Range(0, count).Where(c => widths[c] < natural[c]).Select(c => widths[c]).ToArray();
                Assert.True(cut.Max() - cut.Min() <= 1, label);
                Assert.All(Enumerable.Range(0, count).Where(c => widths[c] == natural[c]), c => Assert.True(widths[c] <= cut.Max() + 1, label));
            }

            var dataFirst = RtfWriter.FitColumnsToData(natural, data, budget);
            for (int c = 0; c < count; c++)
            {
                Assert.True(dataFirst[c] <= natural[c], label);
                if (data.Sum() + gaps <= budget)
                {
                    Assert.True(dataFirst[c] >= data[c], label);
                }
            }

            if (!fits && data.Sum(width => Math.Min(width, RtfWriter.MinColumnChars)) + gaps <= budget)
            {
                Assert.True(dataFirst.Sum() + gaps == budget, label);
            }
        }
    }

    public static TheoryData<string, int, string[]> WrapCases => new()
    {
        { "Foundations: pick rule, offline trade replay, score, full cost table", 20, ["Foundations: pick", "rule, offline trade", "replay, score, full", "cost table"] },
        { "abc def", 3, ["abc", "def"] },            // the blank after a full line is where it breaks
        { "abcdefgh", 3, ["abc", "def", "gh"] },     // a word wider than the column is cut
        { "ab  cd", 2, ["ab", "cd"] },               // a continuation line starts at the next word
        { "one\ntwo", 10, ["one", "two"] },          // a cell's own line break (a <br>) is kept
        { "one \n\ntwo", 10, ["one", string.Empty, "two"] },
        { string.Empty, 5, [string.Empty] },         // an empty cell is one empty line
        { "fits", 4, ["fits"] },
        { "x", 0, ["x"] },                           // a width below 1 counts as 1
        { "中文字符", 4, ["中文", "字符"] },         // two characters each
        { "✅ done", 4, ["✅", "done"] },
        { "中", 1, ["中"] },                         // a character wider than the column still moves on
        { "e\u0301e\u0301e\u0301", 2, ["e\u0301e\u0301", "e\u0301"] }, // a letter and its accent stay together
    };

    [Theory]
    [MemberData(nameof(WrapCases))]
    public void WrapCell_BreaksBetweenWords(string text, int width, string[] expected) =>
        Assert.Equal(expected, RtfWriter.WrapCell(text, width));

    public static TheoryData<string, int> WidthCases => new()
    {
        { string.Empty, 0 },
        { "abc", 3 },
        { "Ünïcödé", 7 },
        { "中文", 4 },              // CJK ideographs
        { "テキスト", 8 },          // katakana
        { "한국어", 6 },            // Hangul
        { "１２", 4 },              // fullwidth digits
        { "✅", 2 },                // an emoji in the dingbats block
        { "⚠\uFE0F", 2 },           // a symbol drawn as an emoji (the variation selector)
        { "\U0001F44D\U0001F3FD", 2 },              // an emoji and its skin tone: one grapheme
        { "e\u0301", 1 },           // a letter and a combining accent
        { "\u200Fא", 1 },           // a right-to-left mark takes no room
        { "a\u200Bb", 2 },          // nor a zero-width space
        { "─│", 2 },                // box drawing is in the code font
    };

    [Theory]
    [MemberData(nameof(WidthCases))]
    public void CellWidth_CountsWideAndZeroWidthCharacters(string text, int expected) =>
        Assert.Equal(expected, RtfWriter.CellWidth(text));

    /// <summary>A case of its own: theory data must round-trip through text, which a lone surrogate does not.</summary>
    [Fact]
    public void CellWidth_LoneSurrogateIsOneCharacter()
    {
        Assert.Equal(1, RtfWriter.CellWidth("\uD800"));
        Assert.Equal(3, RtfWriter.CellWidth("a\uDC00b"));
        Assert.Equal(["ab", "\uD800c"], RtfWriter.WrapCell("ab\uD800c", 2));
    }

    /// <summary>Wrapping the header leaves the goals 33 characters: 8 lines, where cutting the widest columns evenly takes 9.</summary>
    [Fact]
    public void Roadmap_InA50CharacterBox_WrapsTheHeaderAndTheGoals()
    {
        var rtf = Draw(Roadmap, Unbounded with { TextWidth = 405 });
        Assert.Equal(
            "Phase\tGoal\tComputes\n\t\toption\n\t\tprofit\n" +
            "─────\t" + new string('─', 33) + "\t────────\n" +
            "P0\tBC-TEST foundations: pick rule,\tNo\n\toffline trade replay, score, full\n\tcost table\n" +
            "P1\tBC-TEST live paper trading with\tYes\n\tthe same rules",
            TextViewRenderingTests.RtfText(rtf));
        Assert.Contains(@"\pard\tx840\tx5040\sa0\f1\fs20", rtf, StringComparison.Ordinal);
        Assert.Contains(@"\pard\tx840\tx5040\sa60\f1\fs20", rtf, StringComparison.Ordinal);
        Assert.Contains(@"\pard\tx840\tx5040\sa120\f1\fs20", rtf, StringComparison.Ordinal);
    }

    /// <summary>Cutting the goals keeps the header on one line and takes 4 lines; wrapping the header first would take 6.</summary>
    [Fact]
    public void Roadmap_InA90CharacterBox_CutsTheGoals()
    {
        var text = TextViewRenderingTests.RtfText(Draw(Roadmap, Unbounded with { TextWidth = 728 }));
        Assert.Equal(
            "Phase\tGoal\tComputes option profit\n" +
            "─────\t" + new string('─', 59) + "\t" + new string('─', 22) + "\n" +
            "P0\tBC-TEST foundations: pick rule, offline trade replay,\tNo\n\tscore, full cost table\n" +
            "P1\tBC-TEST live paper trading with the same rules\tYes",
            text);
    }

    [Fact]
    public void Roadmap_WithoutAWidth_KeepsNaturalWidths()
    {
        var rtf = Draw(Roadmap, Unbounded);
        Assert.Equal(
            "Phase\tGoal\tComputes option profit\n" +
            "─────\t" + new string('─', 76) + "\t" + new string('─', 22) + "\n" +
            "P0\tBC-TEST foundations: pick rule, offline trade replay, score, full cost table\tNo\n" +
            "P1\tBC-TEST live paper trading with the same rules\tYes",
            TextViewRenderingTests.RtfText(rtf));
        Assert.DoesNotContain(@"\sa60", rtf, StringComparison.Ordinal);
    }

    /// <summary>At 200 % the 400 DIPs hold 25 characters of 15.6 DIPs, because RTF rounds 26 DIPs to 19.5 points; 1 % stays free.</summary>
    [Fact]
    public void TextWidth_IsKeptBySizeAndFitsFewerCharactersAtALargerSize()
    {
        var style = Unbounded with { TextWidth = 400, ProseSize = 26, CodeSize = 26 };
        Assert.Equal(400, style.TextWidth);
        var text = TextViewRenderingTests.RtfText(Draw(Roadmap, style));
        Assert.StartsWith("Phase\tGoal\tComputes\n\t\toption\n\t\tprofit\n─────\t────────\t────────\nP0\tBC-TEST\tNo\n", text, StringComparison.Ordinal);
    }

    /// <summary>Consolas draws a 13⅓-DIP character 7.33 DIPs wide, so 400 DIPs hold 54 characters, with 1 % left free.</summary>
    [Fact]
    public void CodeAdvance_SetsTheStopsAndTheFit()
    {
        var consolas = Unbounded with { TextWidth = 400, CodeAdvanceEm = 1126 / 2048.0 };
        var rtf = Draw(Roadmap, consolas);
        var lines = TextViewRenderingTests.RtfText(rtf).Split('\n');
        Assert.Equal("Phase\tGoal\tComputes option profit", lines[0]);
        Assert.Equal("─────\t" + new string('─', 23) + "\t" + new string('─', 22), lines[1]);
        Assert.Equal("P0\tBC-TEST foundations:\tNo", lines[2]);
        Assert.Contains(@"\pard\tx770\tx3519\sa0", rtf, StringComparison.Ordinal);

        // A small table keeps its natural widths, its stop at the measured advance: 3 characters, 330 twips.
        Assert.Contains(@"\pard\tx330\sa0", Draw("| A | Bee |\n|---|---|\n| 1 | 2 |", consolas), StringComparison.Ordinal);

        // An advance that is not a number counts as not measured (0.6 em: 3 characters are 360 twips).
        Assert.Contains(@"\pard\tx360\sa0", Draw("| A | Bee |\n|---|---|\n| 1 | 2 |", Unbounded with { CodeAdvanceEm = double.NaN }), StringComparison.Ordinal);
    }

    [Fact]
    public void QuotedTable_IsFittedRightOfItsIndentation()
    {
        const string Table = "| Key | Value |\n|---|---|\n| a | BC-TEST one two three four five six seven eight nine ten |";
        var quoted = TextViewRenderingTests.RtfText(Draw("> " + Table.Replace("\n", "\n> ", StringComparison.Ordinal), Unbounded with { TextWidth = 372 }));
        Assert.Equal(
            "Key\tValue\n───\t" + new string('─', 38) + "\na\tBC-TEST one two three four five six\n\tseven eight nine ten",
            quoted);

        var atTheMargin = TextViewRenderingTests.RtfText(Draw(Table, Unbounded with { TextWidth = 372 }));
        Assert.Equal(
            "Key\tValue\n───\t" + new string('─', 41) + "\na\tBC-TEST one two three four five six seven\n\teight nine ten",
            atTheMargin);
    }

    /// <summary>A tab would jump to the next column's stop.</summary>
    [Fact]
    public void Cells_KeepTheirLineBreaks_AndLoseTabs()
    {
        var text = TextViewRenderingTests.RtfText(Draw("| A | B |\n|---|---|\n| one<br>two | x\ty |", Unbounded));
        Assert.Equal("A\tB\n───\t───\none\tx y\ntwo", text);
    }

    [Fact]
    public void TableOfMoreColumnsThanStops_UsesBlanks()
    {
        var header = string.Concat(Enumerable.Range(0, 34).Select(i => $"| c{i} "));
        var rule = string.Concat(Enumerable.Repeat("|---", 34));
        var row = string.Concat(Enumerable.Range(0, 34).Select(i => i % 2 == 0 ? "| x " : "| yyy "));
        var rtf = Draw($"{header}|\n{rule}|\n{row}|", Unbounded);
        Assert.DoesNotContain(@"\tx", rtf, StringComparison.Ordinal);
        var lines = TextViewRenderingTests.RtfText(rtf).Split('\n');
        Assert.DoesNotContain('\t', lines[2]);

        // The columns are 2 ("c0" over "x") and 3 ("c1" over "yyy") characters wide, each followed by the 2-character gap.
        Assert.StartsWith("c0  c1   c2  c3   ", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("──  ───  ──  ───  ", lines[1], StringComparison.Ordinal);
        Assert.StartsWith("x   yyy  x   yyy  ", lines[2], StringComparison.Ordinal);
    }

    [Fact]
    public void RandomTables_NeverOverflowAColumnOrLoseACharacter()
    {
        string[] words = ["BC", "test", "a", "row", "foundations:", "replay,", "中文", "✅", "日本語テキスト", "x", "averyveryverylongwordthatmustbecut", "Ünïcödé", "e\u0301", "\U0001F44D\U0001F3FD", "⚠\uFE0F", "42", "<br>"];
        var random = new Random(20261120);
        var token = TestContext.Current.CancellationToken;
        for (int round = 0; round < 1000; round++)
        {
            int columns = random.Next(1, 7);
            int rows = random.Next(1, 6);
            var cells = new List<string[]>();
            var markdown = new StringBuilder();
            for (int r = 0; r <= rows; r++)
            {
                var row = new string[columns];
                for (int c = 0; c < columns; c++)
                {
                    // A header cell holds a word at least (a header row of nothing is no table); a body cell may be empty.
                    row[c] = string.Join(' ', Enumerable.Range(0, random.Next(r == 0 ? 1 : 0, 9)).Select(_ => words[random.Next(words.Length)]));
                }

                cells.Add(row);
                markdown.Append("| ").Append(string.Join(" | ", row)).Append(" |\n");
                if (r == 0)
                {
                    markdown.Append(string.Concat(Enumerable.Repeat("|---", columns))).Append("|\n");
                }
            }

            // At most this many characters: the writer leaves 1 % of the width free besides.
            double width = random.Next(40, 1400);
            int budget = (int)Math.Floor(width / 8.0);
            var view = new TextViewRendering(markdown.ToString(), token);
            var lines = TextViewRenderingTests.RtfText(view.ToRtf(SyntaxPalette.Dark, Unbounded with { TextWidth = width }, [], token)).Split('\n');
            string label = $"round {round}, {width} DIPs: {markdown}";

            // The rule under the header gives every column's width.
            var ruleLine = lines.Single(line => line.Length > 0 && line.All(ch => ch is '─' or '\t'));
            int[] widths = [.. ruleLine.Split('\t').Select(piece => piece.Length)];
            Assert.Equal(columns, widths.Length);
            long gaps = RtfWriter.ColumnGapChars * (columns - 1L);
            if (widths.Sum(w => Math.Min(w, RtfWriter.MinColumnChars)) + gaps <= budget)
            {
                Assert.True(widths.Sum() + gaps <= budget, label);
            }

            foreach (var line in lines.Where(line => !ReferenceEquals(line, ruleLine)))
            {
                var pieces = line.Split('\t');
                Assert.True(pieces.Length <= columns, label);
                for (int c = 0; c < pieces.Length; c++)
                {
                    bool oneGrapheme = new StringInfo(pieces[c]).LengthInTextElements <= 1;
                    Assert.True(RtfWriter.CellWidth(pieces[c]) <= widths[c] || oneGrapheme, $"{label}\nline \"{line}\", column {c}");
                }
            }

            // Every non-blank character of the cells is drawn, in the same numbers (a <br> is a line break, not text).
            static string Ink(IEnumerable<string> texts) =>
                new([.. string.Concat(texts).Replace("<br>", string.Empty, StringComparison.Ordinal).Where(ch => !char.IsWhiteSpace(ch)).Order()]);
            Assert.Equal(Ink(cells.SelectMany(row => row)), Ink(lines.Where(line => !ReferenceEquals(line, ruleLine))));
        }
    }

    private static string Draw(string markdown, TextViewStyle style)
    {
        var token = TestContext.Current.CancellationToken;
        return new TextViewRendering(markdown, token).ToRtf(SyntaxPalette.Dark, style, [], token);
    }
}
