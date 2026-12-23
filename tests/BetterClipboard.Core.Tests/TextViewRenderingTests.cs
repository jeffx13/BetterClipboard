using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.TextView;

namespace BetterClipboard.Core.Tests;

/// <summary>What the viewer draws, read back from its RTF.</summary>
public sealed partial class TextViewRenderingTests
{
    private static readonly TextViewStyle Style = new("Cascadia Mono", "Cascadia Mono", 13, 13);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    /// <summary>Tables that line up only as they were typed.</summary>
    public static TheoryData<string, string> TypedTables => new()
    {
        { "psql", " id | name  | price\n----+-------+-------\n  1 | apple |  1.50\n  2 | pear  |  0.75\n(2 rows)" },
        { "PowerShell Format-Table", "Name                           Value\n----                           -----\nPSVersion                      7.5.8\nPSEdition                      Core" },
        { "PowerShell Get-Process", " NPM(K)    PM(M)      WS(M)     CPU(s)      Id  SI ProcessName\n ------    -----      -----     ------      --  -- -----------\n     29    12.34      45.67       1.23    1234   1 demo" },
        { "box drawing", "┌────┬───────┐\n│ id │ name  │\n├────┼───────┤\n│ 1  │ apple │\n└────┴───────┘" },
        { "MySQL", "+----+------+\n| id | name |\n+----+------+\n|  1 | demo |\n+----+------+" },
        { "dashed border", "-----------------\n| id | name     |\n-----------------\n| 1  | demo     |\n-----------------" },
        { "tab-separated", "Name\tAge\tCity\nBob\t30\tHaifa\nAlice\t24\tOslo" },
        { "sqlite column mode", "id  name\n--  ----\n1   demo" },
        { "pandas", "   id  name  price\n0   1  demo   1.50\n1   2  pear   0.75" },
        { "kubectl", "NAME      READY   STATUS    RESTARTS   AGE\nweb-1     1/1     Running   0          5d" },
        { "paths ending in a backslash", "Copied to:\nC:\\out\\\nD:\\backup\\" },
    };

    [Fact]
    public void Code_KeepsEveryCharacter()
    {
        const string Text = "if (a) { b = \"c\\d\"; }\n\tשלום 😀 \u202Ex\n{}\\ end";
        var view = TextViewRendering.Create(TextViewSource.Create(Text), formatted: false, Token);
        string rtf = RtfWriter.Code(Text, SyntaxHighlighter.Tokenize(Text, TextLanguage.CSharp), SyntaxPalette.Dark, Style);

        Assert.StartsWith(@"{\rtf1", rtf, StringComparison.Ordinal);
        Assert.Equal(Text, RtfText(rtf));
        Assert.Equal(Text, RtfText(view.ToRtf(SyntaxPalette.Light, Style, [], Token)));
        Assert.Contains(@"\fs20", rtf, StringComparison.Ordinal); // 13 pixels are 19.5 half-points
        Assert.Equal("a␁b␡", RtfText(RtfWriter.Code("a\u0001b\u007F", [], SyntaxPalette.Light, Style)));
    }

    [Fact]
    public void Code_HasTheColorsOfItsKinds()
    {
        string rtf = RtfWriter.Code("int x;", SyntaxHighlighter.Tokenize("int x;", TextLanguage.CSharp), SyntaxPalette.Dark, Style);
        Assert.Contains(0xD4D4D4u, ColorTable(rtf));
        Assert.Contains(0x4EC9B0u, ColorTable(rtf));
    }

    [Fact]
    public void Markdown_DrawsEveryBlock()
    {
        const string Markdown = "# Plan\n\nShip **Friday**.\nSecond line kept.\n\n- one\n- [x] done\n\n```xml\n<a>1</a>\n```\n\n| A | Bee |\n|---|---|\n| 1 | 2 |\n\n---\n> quoted";
        string rtf = Draw(Markdown);
        string text = RtfText(rtf);

        Assert.StartsWith("Plan\nShip Friday.\nSecond line kept.\n•\tone\n☑\tdone\n<a>1</a>\nA\tBee\n─\t───\n1\t2\n" + new string('─', 32), text, StringComparison.Ordinal);
        Assert.EndsWith("quoted", text, StringComparison.Ordinal);
        Assert.Equal(["Cascadia Mono", "Cascadia Mono", "Segoe UI Symbol"], FontTable(rtf));

        // The block of XML has XML's colors.
        Assert.Contains(SyntaxPalette.Dark.ColorOf(TokenKind.Tag), ColorTable(rtf));
    }

    [Fact]
    public void Markdown_DrawsTablesAndBlocksInsideQuotes()
    {
        string rtf = Draw("**● Log**\n> ## Fills\n> - one\n>\n> | A | Bee |\n> |---|---|\n> | 1 | 2 |\n>\n> > | X |\n> > |---|\n> > | 9 |\n>\n> ```xml\n> <a>1</a>\n> ```");

        Assert.Equal("● Log\nFills\n•\tone\nA\tBee\n─\t───\n1\t2\nX\n─\n9\n<a>1</a>", RtfText(rtf));

        // Quoted text is paler and moved in, once per level; the second column starts past the quote's 18 pixels and three letters of 8.
        int pale = Array.IndexOf(ColorTable(rtf), SyntaxPalette.Dark.Secondary) + 1;
        Assert.True(pale > 0);
        Assert.Contains($@"\pard\li270\tx630\sa0\f1\fs20\cf{pale}\b ", rtf, StringComparison.Ordinal);
        Assert.Contains($@"\pard\li540\sa0\f1\fs20\cf{pale}\b ", rtf, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_DrawsTablesInsideBlocksThatAreNoCode()
    {
        Assert.Equal("Report\nA\tBee\n─\t───\n1\t2\nend", RtfText(Draw("```\nReport\n| A | Bee |\n|---|---|\n| 1 | 2 |\nend\n```")));
        Assert.Equal("A\n─\n1", RtfText(Draw("> ```text\n> | A |\n> |---|\n> | 1 |\n> ```")));

        const string Python = "TABLE = \"\"\"\n| A | Bee |\n|---|---|\n| 1 | 2 |\n\"\"\"";
        Assert.Equal(Python, RtfText(Draw("```python\n" + Python + "\n```")));
    }

    [Fact]
    public void Markdown_ItsLinksCanBeFoundAgain()
    {
        var links = new List<Uri>();
        string rtf = new TextViewRendering("[one](https://a.example)[two **bold**](https://b.example)\n\n| A |\n|---|\n| https://c.example |", Token)
            .ToRtf(SyntaxPalette.Dark, Style, links, Token);

        var numbered = LinkedText().Matches(rtf).Select(match => (match.Groups[2].Value, links[RtfWriter.LinkOf(Part(match, 1) / 2.0)].Host));
        Assert.Equal([("one", "a.example"), ("two ", "b.example"), ("bold", "b.example"), ("https://c.example", "c.example")], numbered);
        Assert.Equal(-1, RtfWriter.LinkOf(0));

        // The rest of a wrapped cell belongs to the link, too.
        links.Clear();
        rtf = new TextViewRendering("| [one two three](https://d.example) four |\n|---|", Token).ToRtf(SyntaxPalette.Dark, Style with { TextWidth = 60 }, links, Token);
        Assert.Equal(["one two", "three"], LinkedText().Matches(rtf).Select(match => match.Groups[2].Value));
        Assert.Single(links);

        // Two places on one page: Uri calls such links equal.
        links.Clear();
        rtf = new TextViewRendering("[one](https://e.example/page#one)[two](https://e.example/page#two), [three](https://e.example/page#three)", Token)
            .ToRtf(SyntaxPalette.Dark, Style, links, Token);
        Assert.Equal([("one", "#one"), ("two", "#two"), ("three", "#three")],
            LinkedText().Matches(rtf).Select(match => (match.Groups[2].Value, links[RtfWriter.LinkOf(Part(match, 1) / 2.0)].Fragment)));
    }

    [Fact]
    public void Markdown_LongNumbersKeepTheirGap()
    {
        string rtf = Draw("1. one\n10. ten\n\n- bullet");

        Assert.Equal("1.\tone\n10.\tten\n•\tbullet", RtfText(rtf));
        Assert.Contains(@"\pard\fi-351\li351\tx351", rtf, StringComparison.Ordinal);
        Assert.Contains(@"\pard\fi-468\li468\tx468", rtf, StringComparison.Ordinal);
        Assert.Contains(@"\pard\fi-240\li240\tx240", rtf, StringComparison.Ordinal);
    }

    [Fact]
    public void Markdown_AnyNestingDraws()
    {
        string[] pieces = ["> ", ">", "> > ", "| a ", "| b |", "|---|", "|---|---|", "```", "~~~", "- ", "1. ", "  ", "    ", "\t", "\n", "\n", "\n\n", "# ", "text", "**", "`", "BC"];
        var random = new Random(20261120);
        for (int round = 0; round < 1000; round++)
        {
            string markdown = string.Concat(Enumerable.Range(0, random.Next(1, 80)).Select(_ => pieces[random.Next(pieces.Length)]));
            string text = RtfText(Draw(markdown));
            Assert.True(text.Count(c => c == '|') <= markdown.Count(c => c == '|'), markdown);
        }
    }

    [Theory]
    [MemberData(nameof(TypedTables))]
    public void Markdown_LeavesTypedTablesAsTheyAre(string name, string table) => Assert.True(table == RtfText(Draw(table)), name);

    [Fact]
    public void Markdown_LeavesAnyTypedColumnsAsTheyAre()
    {
        string[] starts = ["BC", "test", "42", "│", "=", "└──", "Ω"];
        string[] pieces = ["BC", "test", "42", "7", " ", "  ", "    ", "\t", "|", "+", "-", "--", "──", "│", "┼", ":", "/", "%", "=", "Ω"];
        string[] dashed = ["---", "----  ---", " ------    -----", "-----------------", "--- --- ---"];
        var random = new Random(20261116);
        for (int round = 0; round < 500; round++)
        {
            var lines = new List<string>();
            int count = random.Next(1, 12);
            for (int i = 0; i < count; i++)
            {
                // Two dashed lines in a row would be a rule, not a table's.
                lines.Add(i > 0 && !dashed.Contains(lines[^1]) && random.Next(4) == 0
                    ? dashed[random.Next(dashed.Length)]
                    : new string(' ', random.Next(0, 6)) + starts[random.Next(starts.Length)]
                        + string.Concat(Enumerable.Range(0, random.Next(0, 10)).Select(_ => pieces[random.Next(pieces.Length)])));
            }

            Assert.Equal(string.Join('\n', lines.Select(line => line.TrimEnd())), RtfText(Draw(string.Join('\n', lines))));
        }
    }

    [Fact]
    public void Look_IsOfferedOnlyWhereItChangesSomething()
    {
        var minified = TextViewSource.Create("<r><a>1</a><b>2</b></r>");
        Assert.Equal((TextLanguage.Xml, true), (minified.Language, minified.HasFormattedLook));
        Assert.Equal("<r>\n  <a>1</a>\n  <b>2</b>\n</r>", TextViewRendering.Create(minified, formatted: true, Token).Text);
        Assert.Equal(minified.Text, TextViewRendering.Create(minified, formatted: false, Token).Text);

        var tidy = TextViewSource.Create(TextLanguageDetectorTests.HeartbeatXml);
        Assert.Equal((TextLanguage.Xml, false), (tidy.Language, tidy.HasFormattedLook));

        var markdown = TextViewSource.Create("# x\n\n*y*");
        Assert.True(markdown.HasFormattedLook);
        Assert.True(TextViewRendering.Create(markdown, formatted: true, Token).IsDocument);
        Assert.False(TextViewRendering.Create(markdown, formatted: false, Token).IsDocument);

        var tooLong = TextViewSource.Create("# x\n\n*y*\n" + string.Concat(Enumerable.Repeat("- A line of a list that goes on.\n", TextViewSource.MarkdownMaxChars / 30)));
        Assert.Equal((TextLanguage.Markdown, false), (tooLong.Language, tooLong.HasFormattedLook));
        Assert.False(TextViewRendering.Create(tooLong, formatted: true, Token).IsDocument);
    }

    [Fact]
    public void Source_HasOneKindOfLineBreak()
    {
        Assert.Equal("a\nb\nc\nd\ne", TextViewSource.Normalize("\uFEFFa\r\nb\rc\u2028d\u2029e"));
        Assert.Equal("a\nb", TextViewSource.Normalize("a\nb"));
    }

    [Theory]
    [InlineData("js title=app.js", TextLanguage.JavaScript)]
    [InlineData("C#", TextLanguage.CSharp)]
    [InlineData("klingon", null)]
    [InlineData(null, null)]
    public void Fence_NamesItsLanguage(string? info, TextLanguage? expected)
    {
        Assert.Equal(info, ((MarkdownCodeBlock)MarkdownParser.Parse($"```{info}\nx\n```")[0]).Info);
        Assert.Equal(expected, TextLanguages.FromFenceInfo(info));
    }

    /// <summary>The text an RTF reader would show.</summary>
    internal static string RtfText(string rtf)
    {
        var text = new StringBuilder();
        int depth = 0;
        int skipped = 0;
        foreach (Match part in RtfParts().Matches(rtf))
        {
            string word = part.Groups["word"].Value;
            if (part.Value == "{")
            {
                depth++;
            }
            else if (part.Value == "}")
            {
                skipped = skipped == depth ? 0 : skipped;
                depth--;
            }
            else if (word is "fonttbl" or "colortbl")
            {
                skipped = depth;
            }
            else if (skipped == 0)
            {
                text.Append(word switch
                {
                    "par" or "line" => "\n",
                    "tab" => "\t",
                    "u" => (char)(ushort)short.Parse(part.Groups["number"].Value, CultureInfo.InvariantCulture),
                    "" => part.Groups["plain"].Value,
                    _ => null,
                });
            }
        }

        return text.ToString();
    }

    private static string Draw(string markdown) => new TextViewRendering(markdown, Token).ToRtf(SyntaxPalette.Dark, Style, [], Token);

    private static uint[] ColorTable(string rtf) =>
        [.. Colors().Matches(rtf).Select(match => (Part(match, 1) << 16) | (Part(match, 2) << 8) | Part(match, 3))];

    private static uint Part(Match match, int group) => uint.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

    private static string[] FontTable(string rtf) => [.. Fonts().Matches(rtf).Select(match => match.Groups[1].Value)];

    [GeneratedRegex(@"[{}]|\\(?<plain>[\\{}])|\\(?<word>u)(?<number>-?\d+) ?.|\\(?<word>[a-z]+)(-?\d+)? ?|[\r\n]|(?<plain>[^\\{}\r\n]+)")]
    private static partial Regex RtfParts();

    [GeneratedRegex(@"\\red(\d+)\\green(\d+)\\blue(\d+);")]
    private static partial Regex Colors();

    [GeneratedRegex(@"\\kerning(\d+) ([^}]*)}")]
    private static partial Regex LinkedText();

    [GeneratedRegex(@"\\fcharset\d+ ([^;]*);")]
    private static partial Regex Fonts();
}
