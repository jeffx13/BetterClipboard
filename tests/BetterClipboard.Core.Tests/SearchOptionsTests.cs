using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class SearchMatcherTests
{
    [Fact]
    public void Create_BlankIsNoSearch()
    {
        Assert.Null(SearchMatcher.Create(null, SearchOptions.Regex));
        Assert.Null(SearchMatcher.Create("   ", SearchOptions.MatchCase | SearchOptions.WholeWord));
    }

    [Fact]
    public void Words_AllRequired_CaseOnlyWithMatchCase()
    {
        var plain = Matcher("hello WORLD", SearchOptions.WholeWord);
        Assert.True(plain.IsMatch("Hello world, again"));
        Assert.False(plain.IsMatch("hello there"));

        var exact = Matcher("Hello", SearchOptions.MatchCase);
        Assert.True(exact.IsMatch("Say Hello"));
        Assert.False(exact.IsMatch("say hello"));

        // Under match case both spellings are separate requirements (the classic search drops one as a duplicate).
        var both = Matcher("Foo foo", SearchOptions.MatchCase);
        Assert.False(both.IsMatch("Foo only"));
        Assert.True(both.IsMatch("Foo and foo"));
    }

    [Theory]
    [InlineData("log", "the log file", true)]
    [InlineData("log", "log", true)]
    [InlineData("log", "log.txt", true)]
    [InlineData("log", "my-log", true)]
    [InlineData("log", "login", false)]
    [InlineData("log", "catalog", false)]
    [InlineData("log", "my_log", false)] // '_' is a word character, as in \w
    [InlineData("log", "log2", false)]
    [InlineData(".cs", "file.cs", true)] // starts with a separator: no boundary needed before it
    [InlineData("-v", "run -v now", true)] // \b-v would fail here
    [InlineData("a-a", "xa-a-a", true)] // the first occurrence fails, the overlapping one at 3 stands alone
    [InlineData("שלום", "שלום עולם", true)]
    [InlineData("שלום", "שלומי", false)]
    [InlineData("naïve", "a naïve plan", true)]
    public void WholeWord_FollowsTheBoundaryRule(string term, string text, bool expected)
    {
        Assert.Equal(expected, Matcher(term, SearchOptions.WholeWord).IsMatch(text));
    }

    [Fact]
    public void WholeWord_ReadsRunesNotChars()
    {
        const string Text = "x\U0001D400y"; // MATHEMATICAL BOLD CAPITAL A (a letter, two UTF-16 units) between x and y
        Assert.False(SearchMatcher.IsWholeWord(Text, 3, 1));
        Assert.False(SearchMatcher.IsWholeWord(Text, 0, 1));
        Assert.True(SearchMatcher.IsWholeWord(Text, 0, Text.Length));
        Assert.Throws<ArgumentOutOfRangeException>(() => SearchMatcher.IsWholeWord(Text, 2, 3));
    }

    [Fact]
    public void Regex_CaseLinesAndWholeWord()
    {
        Assert.True(Matcher(@"err\w+", SearchOptions.Regex).IsMatch("An ERROR occurred"));
        Assert.False(Matcher(@"err\w+", SearchOptions.Regex | SearchOptions.MatchCase).IsMatch("An ERROR occurred"));

        var line = Matcher(@"^\d{3}-\d{4}$", SearchOptions.Regex);
        Assert.True(line.IsMatch("name\r\n555-1234\r\nmore"));
        Assert.True(line.IsMatch("first\rsecond\r555-0000"));
        Assert.False(line.IsMatch("call 555-1234 now"));

        var digits = Matcher(@"\d+", SearchOptions.Regex | SearchOptions.WholeWord);
        Assert.False(digits.IsMatch("abc123"));
        Assert.True(digits.IsMatch("abc123 and 42"));

        // Spaces belong to a pattern, unlike words.
        Assert.False(Matcher("foo bar", SearchOptions.Regex).IsMatch("bar foo"));
        Assert.True(Matcher("foo bar", SearchOptions.Regex).IsMatch("a foo bar b"));
    }

    [Fact]
    public void EmptyText_NeverMatches()
    {
        var anything = Matcher(".*", SearchOptions.Regex);
        Assert.False(anything.IsMatch(string.Empty));
        Assert.False(anything.IsMatch(null));
        Assert.True(anything.IsMatch("x"));
    }

    [Fact]
    public void Regex_Invalid_IsRefusedWithAReason()
    {
        var ex = Assert.Throws<SearchPatternException>(() => SearchMatcher.Create("foo(", SearchOptions.Regex));
        Assert.Equal("Not enough )'s.", ex.Reason);
        Assert.Equal(4, ex.Offset);
        Assert.Equal("foo(", ex.Pattern);
        Assert.IsAssignableFrom<ArgumentException>(ex);

        // The same text is fine as words: only a pattern can be invalid.
        Assert.True(Matcher("foo(", SearchOptions.None).IsMatch("call foo(1)"));
    }

    [Fact]
    public void Regex_CatastrophicPatterns_CannotHang()
    {
        var text = new string('a', 40) + "!";
        var linear = Matcher("(a+)+b", SearchOptions.Regex);
        Assert.False(linear.IsMatch(text));

        var backtracking = Matcher("(?=a)(a+)+b", SearchOptions.Regex);
        Assert.True(backtracking.IsMatch("aab"));
        var slow = Assert.Throws<SearchTooSlowException>(() => backtracking.IsMatch(text));
        Assert.Equal("(?=a)(a+)+b", slow.Pattern);
    }

    [Fact]
    public void IsMatch_HonorsCancellation()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => Matcher("x", SearchOptions.WholeWord).IsMatch("x", cancelled.Token));
    }

    [Theory]
    [InlineData("clip \"quoted\" 5% ab clip", SearchOptions.None, "\"clip\" AND \"\"\"quoted\"\"\"")]
    [InlineData("ab 中 😀", SearchOptions.None, null)]
    [InlineData("clip", SearchOptions.Fuzzy, null)]
    [InlineData("clip", SearchOptions.Regex, null)]
    public void Index_IsAskedForWordsOfThreeLetters(string search, SearchOptions options, string? expression) =>
        Assert.Equal(expression, SearchIndex.ExpressionFor(search, options));

    private static SearchMatcher Matcher(string search, SearchOptions options) =>
        SearchMatcher.Create(search, options) ?? throw new InvalidOperationException("Blank search.");
}

public sealed class SearchOptionsStoreTests : IDisposable
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly ClipStore store;

    public SearchOptionsStoreTests()
    {
        store = temp.OpenStore();
    }

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Query_MatchCaseAndWholeWord()
    {
        Add("Hello World", -4);
        Add("hello world", -3);
        Add("login form", -2);
        Add("log file", -1);

        Assert.Equal(2, Search("Hello", SearchOptions.None).Count);
        Assert.Equal(["Hello World"], Previews(Search("Hello", SearchOptions.MatchCase)));
        Assert.Equal(["log file", "login form"], Previews(Search("log", SearchOptions.None)));
        Assert.Equal(["log file"], Previews(Search("log", SearchOptions.WholeWord)));

        // Short words take the LIKE prefilter; a cased non-ASCII one goes to the matcher alone and is still found.
        Add("a b c", 0);
        Add("ÉA x", 1);
        Assert.Equal(["a b c"], Previews(Search("a", SearchOptions.WholeWord)));
        Assert.Equal(["ÉA x"], Previews(Search("éa", SearchOptions.WholeWord)));
    }

    [Fact]
    public void Query_Regex_LinesAndNoImages()
    {
        Add("555-1234", -3);
        Add("call 555-1234 now", -2);
        Add("name\r\n555-0000\r\n", -1);
        store.Upsert(TestData.Image(3), ContentClassifier.Classify(TestData.Image(3))!, null, bumpIfExists: true);

        Assert.Equal(["name\r\n555-0000\r\n", "555-1234"], Texts(Search(@"^\d{3}-\d{4}$", SearchOptions.Regex)));
        Assert.Equal(3, Search(".*", SearchOptions.Regex).Count);
    }

    [Fact]
    public void Query_Regex_KeepsOrderPagingFiltersAndGroups()
    {
        var ids = Enumerable.Range(0, 5).Select(i => Add($"item {i}", i)).ToList();
        Add("other", 10);
        store.SetPinned(ids[0], true, TestData.Now);
        var regex = @"item \d";

        Assert.Equal(["item 0", "item 4", "item 3", "item 2", "item 1"], Previews(Search(regex, SearchOptions.Regex)));
        Assert.Equal(["item 3", "item 2"], Previews(store.Query(new ClipQuery { SearchText = regex, SearchOptions = SearchOptions.Regex, Offset = 2, Limit = 2 })));
        Assert.Empty(store.Query(new ClipQuery { SearchText = regex, SearchOptions = SearchOptions.Regex, Filter = ClipFilter.Images }));

        var group = store.CreateGroup("Work", Presentation.GroupIconCatalog.All[0].Glyph, TestData.Now);
        store.AddToGroup(ids[2], group.Id, TestData.Now);
        Assert.Equal(["item 2"], Previews(store.Query(new ClipQuery { SearchText = regex, SearchOptions = SearchOptions.Regex, GroupId = group.Id })));

        // A plain query on the same (pooled) connection afterwards is unaffected by the function.
        Assert.Equal(6, store.Query(new ClipQuery()).Count);
    }

    [Fact]
    public void Query_Failures_KeepTheirType()
    {
        Add(new string('a', 40) + "!", 0);

        Assert.Throws<SearchPatternException>(() => Search("foo(", SearchOptions.Regex));
        Assert.Throws<SearchTooSlowException>(() => Search("(?=a)(a+)+b", SearchOptions.Regex));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            store.Query(new ClipQuery { SearchText = "a", SearchOptions = SearchOptions.WholeWord }, cancelled.Token));
    }

    private long Add(string text, int minutes)
    {
        var capture = TestData.Text(text, TestData.Now.AddMinutes(minutes));
        return store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: true)!.Entry.Id;
    }

    private IReadOnlyList<ClipEntry> Search(string search, SearchOptions options) =>
        store.Query(new ClipQuery { SearchText = search, SearchOptions = options });

    private static string[] Previews(IReadOnlyList<ClipEntry> entries) => entries.Select(e => e.Preview).ToArray();

    private string[] Texts(IReadOnlyList<ClipEntry> entries) =>
        entries.Select(e => UnicodeTextCodec.Decode(store.GetFormats(e.Id).First(f => f.Name == ClipFormatNames.UnicodeText).Data)).ToArray();
}
