using System.Diagnostics;
using System.Text;
using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Tests;

/// <summary>
/// Blocks are written as one short line each: P: paragraph, H2: heading, L1(•): list item one level in, C: code, T: table, R rule,
/// Q«…» quote with its own blocks.
/// </summary>
public sealed class MarkdownTests
{
    private static string[] Describe(IReadOnlyList<MarkdownBlock> blocks) => blocks.Select(block => block switch
    {
        MarkdownHeading heading => $"H{heading.Level}:{Describe(heading.Inlines)}",
        MarkdownListItem item => $"L{item.Depth}({item.Marker}):{Describe(item.Inlines)}",
        MarkdownCodeBlock code => $"C{In(code.Indent)}:{code.Code.Replace("\n", "⏎", StringComparison.Ordinal)}",
        MarkdownTable table => $"T{In(table.Indent)}:" + string.Join(" / ", table.Rows.Select(row => string.Join(" | ", row.Cells.Select(Describe)))),
        MarkdownRule => "R",
        MarkdownQuote quote => $"Q{In(quote.Indent)}«{string.Join(" ¦ ", Describe(quote.Blocks))}»",
        MarkdownParagraph paragraph => $"P{In(paragraph.Indent)}:{Describe(paragraph.Inlines)}",
        _ => block.GetType().Name,
    }).ToArray();

    private static string Describe(IReadOnlyList<MarkdownInline> inlines)
    {
        var text = new StringBuilder();
        foreach (var inline in inlines)
        {
            var styled = inline.Text.Replace("\n", "⏎", StringComparison.Ordinal);
            if (inline.Style != MarkdownStyle.None)
            {
                var tag = (inline.Style.HasFlag(MarkdownStyle.Bold) ? "b" : string.Empty) + (inline.Style.HasFlag(MarkdownStyle.Italic) ? "i" : string.Empty) +
                          (inline.Style.HasFlag(MarkdownStyle.Code) ? "c" : string.Empty) + (inline.Style.HasFlag(MarkdownStyle.Strikethrough) ? "s" : string.Empty);
                styled = $"[{tag}]{styled}[/]";
            }

            text.Append(inline.Link is null ? styled : $"{{{styled}→{inline.Link.AbsoluteUri}}}");
        }

        return text.ToString();
    }

    private static string Inline(string text) => Describe(MarkdownParser.ParseInline(text));

    private static string In(int indent) => indent > 0 ? indent.ToString(System.Globalization.CultureInfo.InvariantCulture) : string.Empty;

    [Theory]
    [MemberData(nameof(Texts))]
    public void Parse_Blocks(string markdown, string[] expected) => Assert.Equal(expected, Describe(MarkdownParser.Parse(markdown)));

    public static TheoryData<string, string[]> Texts => new()
    {
        { "   \n\n\t\r\n", [] },
        { "Every line\r\nstays.\r\rThe next\nparagraph.\n", ["P:Every line⏎stays.", "P:The next⏎paragraph."] },
        { "  a\n\tb  c\n    d\te   ", ["P:  a⏎\tb  c⏎    d\te"] },
        { "one  \nC:\\x\\\nfour<br>five", ["P:one⏎C:\\x\\⏎four⏎five"] },
        { "# One\n## Two **bold** ##\n###### Six\n####### seven\n#tag\n##\n", ["H1:One", "H2:Two [b]bold[/]", "H6:Six", "P:####### seven⏎#tag", "H2:"] },
        { "<!-- a note\nto self -->\nshown\n<!-- one line -->\nshown too", ["P:shown", "P:shown too"] },

        { "- **Run**: every command,\n  kept.\n  - inside\n    (two lines)\n- next\n    - by four\n* star\n+ plus", ["L0(•):[b]Run[/]: every command,⏎kept.", "L1(•):inside⏎(two lines)", "L0(•):next", "L1(•):by four", "L0(•):star", "L0(•):plus"] },
        { "- top\n\t- by a tab", ["L0(•):top", "L1(•):by a tab"] },
        { "-   item\n    same column\n        deeper\nlazy", ["L0(•):item⏎same column⏎    deeper⏎lazy"] },
        { "- item\n\n  more\n\n    further\n\n- next\n\nbody\n- new list", ["L0(•):item", "P1:more", "P1:  further", "L0(•):next", "P:body", "L0(•):new list"] },
        { "1. first\n2) second\n   - inside\n10. tenth\n\n- [ ] open\n- [x] done\n-\n-no blank", ["L0(1.):first", "L0(2.):second", "L1(•):inside", "L0(10.):tenth", "L0(☐):open", "L0(☑):done⏎-⏎-no blank"] },
        { "It shipped in\n2026. It was fast.", ["P:It shipped in⏎2026. It was fast."] },
        { "Steps:\n1. one\n2. two", ["P:Steps:", "L0(1.):one", "L0(2.):two"] },

        { "Install:\n\n```powershell\n- **not** a list\n\n  indented\n```\n\n~~~\ntildes ``` inside\n~~~\n- item\n  ```\n  in item\n  ```\nunclosed:\n```\nrest", ["P:Install:", "C:- **not** a list⏎⏎  indented", "C:tildes ``` inside", "L0(•):item", "C1:in item", "P:unclosed:", "C:rest"] },
        { "```a b``` end", ["P:[c]a b[/] end"] },

        { "| File | What |\n|---|:--:|\n| `a.zip` | App + `bclip` |\n| a \\| b | `c | d` |\n| last | open\nafter", ["T:File | What / [c]a.zip[/] | App + [c]bclip[/] / a | b | [c]c | d[/] / last | open", "P:after"] },
        { "| not | a table |", ["P:| not | a table |"] },
        { "- item\n  | x | y |\n  |---|---|\n  | 1 | 2 |\n- next", ["L0(•):item", "T1:x | y / 1 | 2", "L0(•):next"] },
        { "- outer\n  - inner\n    | x |\n    |---|\n    | 1 |\n  - inner two", ["L0(•):outer", "L1(•):inner", "T2:x / 1", "L1(•):inner two"] },
        { "- item\n| x |\n|---|\n| 1 |", ["L0(•):item", "T:x / 1"] },

        // A dashed line that touches text is a line of that text.
        { "text\n\n---\n\n***\n_ _ _\n--", ["P:text", "R", "R", "P:_ _ _⏎--"] },
        { "Name  Value\n----  -----\nBC    1", ["P:Name  Value⏎----  -----⏎BC    1"] },
        { "-----\n| a |\n-----", ["P:-----⏎| a |⏎-----"] },
        { "a\n- - -\nb", ["P:a⏎- - -⏎b"] },
        { "---\n# Title\n___\ntext", ["R", "H1:Title", "P:___⏎text"] },
        { "---\n- item\n---\ntext", ["R", "L0(•):item", "R", "P:text"] },
        { "> quote\n***\ntext", ["Q«P:quote»", "R", "P:text"] },

        { "> quoted **text**\n> second line", ["Q«P:quoted [b]text[/]⏎second line»"] },
        { "> a\n>   b\n>\t\tc", ["Q«P:a⏎  b⏎\tc»"] },
        { "> ## Fills\n> - **Entry:** `F1`\n>   - half\n>\n> | Time | Note |\n> |---|---|\n> | 10:00 | a \\| b |\n>\n> ```text\n> done\n> ```", ["Q«H2:Fills ¦ L0(•):[b]Entry:[/] [c]F1[/] ¦ L1(•):half ¦ T:Time | Note / 10:00 | a | b ¦ C:done»"] },
        { "> a\n> > b\n> > | x | y |\n> > |---|---|\n> > | 1 | 2 |\n> c", ["Q«P:a ¦ Q«P:b ¦ T:x | y / 1 | 2» ¦ P:c»"] },
        { ">> deep\n>>> deeper", ["Q«Q«P:deep ¦ Q«P:deeper»»»"] },
        { "> a long quote that\ngoes on here.\n\nafter", ["Q«P:a long quote that⏎goes on here.»", "P:after"] },
        { "> It shipped in\n2026. It was fast.", ["Q«P:It shipped in⏎2026. It was fast.»"] },
        { "> a\n- b", ["Q«P:a»", "L0(•):b"] },
        { "> | x |\n> |---|\n> | 1 |\nnot a row", ["Q«T:x / 1»", "P:not a row"] },
        { "> ```\n> code\nnot code", ["Q«C:code»", "P:not code"] },
        { "> a\n>\n> b", ["Q«P:a ¦ P:b»"] },
        { "> a\n\n> b", ["Q«P:a»", "Q«P:b»"] },
        { "> ## Title\nnot the title's", ["Q«H2:Title»", "P:not the title's"] },
        { "- item\n  > quoted\n- next\n> quoted", ["L0(•):item", "Q1«P:quoted»", "L0(•):next", "Q«P:quoted»"] },
        { ">\n>", [] },
    };

    [Fact]
    public void SplitTables_CutsACodeBlockAtItsTables()
    {
        var pieces = MarkdownParser.SplitTables(new MarkdownCodeBlock("$ report\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\ndone\n| c |\n|---|", Indent: 1, Info: "text"));
        Assert.Equal(["C1:$ report", "T1:a | b / 1 | 2", "C1:done", "T1:c"], Describe(pieces));
        Assert.All(pieces.OfType<MarkdownCodeBlock>(), piece => Assert.Equal("text", piece.Info));

        var plain = new MarkdownCodeBlock("| not | a table |\nx");
        Assert.Same(plain, Assert.Single(MarkdownParser.SplitTables(plain)));
        Assert.Equal(["C:⏎⏎lead", "T:a"], Describe(MarkdownParser.SplitTables(new MarkdownCodeBlock("\n\nlead\n\n| a |\n|---|"))));
    }

    [Theory]
    [InlineData("plain", "plain")]
    [InlineData("**bold**", "[b]bold[/]")]
    [InlineData("__bold__", "[b]bold[/]")]
    [InlineData("*italic*", "[i]italic[/]")]
    [InlineData("_italic_", "[i]italic[/]")]
    [InlineData("***both***", "[bi]both[/]")]
    [InlineData("**a *b* c**", "[b]a [/][bi]b[/][b] c[/]")]
    [InlineData("*a **b** c*", "[i]a [/][bi]b[/][i] c[/]")]
    [InlineData("~~gone~~", "[s]gone[/]")]
    [InlineData("`code`", "[c]code[/]")]
    [InlineData("**`bold code`**", "[bc]bold code[/]")]
    [InlineData("`` a ` b ``", "[c]a ` b[/]")]
    [InlineData("a `**not bold**` b", "a [c]**not bold**[/] b")]
    [InlineData("**Ctrl+Enter** runs, **Ctrl+Shift+Enter** too", "[b]Ctrl+Enter[/] runs, [b]Ctrl+Shift+Enter[/] too")]
    [InlineData("*Settings › Integrations*, and", "[i]Settings › Integrations[/], and")]
    public void ParseInline_ReadsEmphasisAndCode(string markdown, string expected)
    {
        Assert.Equal(expected, Inline(markdown));
    }

    [Theory]
    [InlineData("2 * 3 * 4", "2 * 3 * 4")]
    [InlineData("snake_case_name and SHA256SUMS_txt", "snake_case_name and SHA256SUMS_txt")]
    [InlineData("*not closed", "*not closed")]
    [InlineData("**not closed", "**not closed")]
    [InlineData("a ** b ** c", "a ** b ** c")]
    [InlineData(@"\*literal\* \_x\_ \\ \`", @"*literal* _x_ \ `")]
    [InlineData("`unclosed", "`unclosed")]
    [InlineData("~single~ and ~~open", "~single~ and ~~open")]
    [InlineData("****", "****")]
    [InlineData("a_b_ c", "a_b_ c")]
    [InlineData("Win+V … C:\\Users\\me", "Win+V … C:\\Users\\me")]
    public void ParseInline_LeavesOtherMarksAlone(string markdown, string expected)
    {
        Assert.Equal(expected, Inline(markdown));
    }

    [Theory]
    [InlineData("[Privacy](https://github.com/Nucs/BetterClipboard#privacy) in the README", "{Privacy→https://github.com/Nucs/BetterClipboard#privacy} in the README")]
    [InlineData("[t](https://example.org/a \"title\")", "{t→https://example.org/a}")]
    [InlineData("[**b** and `c`](https://example.org/)", "{[b]b[/]→https://example.org/}{ and →https://example.org/}{[c]c[/]→https://example.org/}")]
    [InlineData("[w](https://en.wikipedia.org/wiki/A_(b))", "{w→https://en.wikipedia.org/wiki/A_(b)}")]
    [InlineData("[t](<https://example.org/x y>)", "t")]
    [InlineData("<https://example.org/auto>", "{https://example.org/auto→https://example.org/auto}")]
    [InlineData("see https://example.org/page, then", "see {https://example.org/page→https://example.org/page}, then")]
    [InlineData("(https://example.org/a_(b)) end.", "({https://example.org/a_(b)→https://example.org/a_(b)}) end.")]
    [InlineData("**bold https://example.org/x**", "[b]bold [/]{[b]https://example.org/x[/]→https://example.org/x}")]
    [InlineData("![shot](https://example.org/s.png)", "{shot→https://example.org/s.png}")]
    [InlineData("![](https://example.org/s.png)", "{image→https://example.org/s.png}")]
    public void ParseInline_ReadsLinks(string markdown, string expected)
    {
        Assert.Equal(expected, Inline(markdown));
    }

    [Theory]
    [InlineData("[run](javascript:alert(1))", "run")]
    [InlineData("[mail](mailto:a@example.org)", "mail")]
    [InlineData("[file](file:///C:/Windows/win.ini)", "file")]
    [InlineData("[relative](docs/a.md)", "relative")]
    [InlineData("[anchor](#privacy)", "anchor")]
    [InlineData("[a] [b] (c)", "[a] [b] (c)")]
    [InlineData("[unclosed and [more", "[unclosed and [more")]
    [InlineData("[t](https://example.org/unclosed", "[t]({https://example.org/unclosed→https://example.org/unclosed}")]
    [InlineData("a < b > c and <b>tag</b>", "a < b > c and <b>tag</b>")]
    [InlineData("xhttps://example.org", "xhttps://example.org")]
    [InlineData("http://", "http://")]
    public void ParseInline_KeepsOtherAddressesAsText(string markdown, string expected)
    {
        Assert.Equal(expected, Inline(markdown));
    }

    [Fact]
    public void ParseInline_DecodesCommonEntities() =>
        Assert.Equal("a & b < c > d \" e ' f ' g\u00A0h &unknown; &", Inline("a &amp; b &lt; c &gt; d &quot; e &#39; f &apos; g&nbsp;h &unknown; &"));

    [Fact]
    public void ParseInline_AVeryLongParagraphIsPlainText()
    {
        var text = "**" + new string('a', MarkdownParser.MaxInlineLength) + "**";
        Assert.Equal(new MarkdownInline(text), Assert.Single(MarkdownParser.ParseInline(text)));
    }

    [Fact]
    public void Parse_StopsAtDeepNesting()
    {
        var links = string.Concat(Enumerable.Repeat("[", 40)) + "x" + string.Concat(Enumerable.Repeat("](https://example.org/)", 40));
        Assert.Contains("x", MarkdownParser.ToPlainText(MarkdownParser.ParseInline(links)), StringComparison.Ordinal);

        var quotes = Assert.Single(Describe(MarkdownParser.Parse(new string('>', 1000) + " BC-TEST\n" + new string('>', 1000) + " more")));
        Assert.Equal(MarkdownParser.MaxNesting, quotes.Count(c => c == '«'));
        Assert.EndsWith(" more" + new string('»', MarkdownParser.MaxNesting), quotes, StringComparison.Ordinal);
    }

    /// <summary>The worst case for a parser that looks for each mark's end again and again.</summary>
    [Theory]
    [InlineData("*a ")]
    [InlineData("**a ")]
    [InlineData("_a ")]
    [InlineData("~~a ")]
    [InlineData("[a ")]
    [InlineData("`a ")]
    [InlineData("![a")]
    [InlineData("<a ")]
    [InlineData("https://")]
    public void ParseInline_StaysFastOnUnclosedMarks(string unit)
    {
        var text = string.Concat(Enumerable.Repeat(unit, MarkdownParser.MaxInlineLength / unit.Length));
        var watch = Stopwatch.StartNew();
        var plain = MarkdownParser.ToPlainText(MarkdownParser.ParseInline(text));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"Parsing took {watch.Elapsed.TotalMilliseconds:0} ms.");
        Assert.Equal(text.Count(c => c == 'a'), plain.Count(c => c == 'a'));
    }

    [Fact]
    public void Parse_NeverThrowsOnRandomMarkup()
    {
        string[] pieces = ["*", "**", "_", "__", "`", "```", "~~", "[", "]", "(", ")", "<", ">", "!", "\\", "|", "-", "#", ">", " ", "  ", "\n", "\n\n", "\t", "1.", "&amp;", "https://e.org/x", "word", "W", "---", "- - -", "***"];
        var random = new Random(20261009);
        for (int round = 0; round < 2000; round++)
        {
            Describe(MarkdownParser.Parse(string.Concat(random.GetItems(pieces, random.Next(1, 60)))));
        }
    }
}
