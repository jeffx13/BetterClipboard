using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Search;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class FuzzyStoreTests : IDisposable
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly ClipStore store;

    public FuzzyStoreTests()
    {
        store = temp.OpenStore();
    }

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Query_FindsWhatTheIndexCannot()
    {
        long munich = Add("BC-TEST Grüße aus München", TimeSpan.FromMinutes(-5));
        long colour = Add("BC-TEST colour palette", TimeSpan.FromMinutes(-4));
        long user = Add("BC-TEST GetUserById(id)", TimeSpan.FromMinutes(-3));
        long foo = Add("BC-TEST foo_bar baz", TimeSpan.FromMinutes(-2));
        Add("BC-TEST unrelated words", TimeSpan.FromMinutes(-1));

        Assert.Empty(store.Query(new ClipQuery { SearchText = "munchen" }, TestContext.Current.CancellationToken));
        Assert.Empty(store.Query(new ClipQuery { SearchText = "color" }, TestContext.Current.CancellationToken));

        const string Munich = "BC-TEST Grüße aus München";
        AssertSingle(munich, FuzzyExpect.Text("munchen", Munich, FuzzyMatcher.WholeWordQuality), Fuzzy("munchen"));
        AssertSingle(munich, FuzzyExpect.Text("grusse", Munich, FuzzyMatcher.WholeWordQuality), Fuzzy("grusse"));
        AssertSingle(colour, FuzzyExpect.Of(FuzzyMatcher.OneTypoQuality, "color", "BC-TEST colour palette", "colour"), Fuzzy("color"));
        AssertSingle(user, FuzzyExpect.Of(FuzzyMatcher.HumpsQuality, "gubi", "BC-TEST GetUserById(id)", "GetUserById"), Fuzzy("gubi"));
        AssertSingle(foo, FuzzyExpect.Of(FuzzyMatcher.JoinedQuality, "foobar", "BC-TEST foo_bar baz", "foo_bar"), Fuzzy("foobar"));
    }

    [Fact]
    public void Query_BestMatchesFirst_ThenPins_ThenNewest()
    {
        long exactShortOldest = Add("BC-TEST invoice", TimeSpan.FromMinutes(-200));
        long exactOld = Add("BC-TEST invoice March", TimeSpan.FromMinutes(-60));
        long prefixNew = Add("BC-TEST invoices April", TimeSpan.FromMinutes(-10));
        long typoNew = Add("BC-TEST invoce sent", TimeSpan.FromMinutes(-1));
        long typoPinned = Add("BC-TEST invoce pinned", TimeSpan.FromMinutes(-100));
        Add("BC-TEST nothing here", TimeSpan.Zero);
        store.SetPinned(typoPinned, true, TestData.Now);

        Assert.Equal([exactShortOldest, prefixNew, exactOld, typoPinned, typoNew], Ids(Fuzzy("invoice", pinnedFirst: true)));
        Assert.Equal([exactShortOldest, prefixNew, exactOld, typoNew, typoPinned], Ids(Fuzzy("invoice", pinnedFirst: false)));

        var qualities = Fuzzy("invoice").ToDictionary(e => e.Id, e => e.SearchQuality);
        Assert.Equal(FuzzyExpect.Text("invoice", "BC-TEST invoice", FuzzyMatcher.WholeWordQuality), qualities[exactShortOldest]);
        Assert.Equal(FuzzyExpect.Text("invoice", "BC-TEST invoice March", FuzzyMatcher.WholeWordQuality), qualities[exactOld]);
        Assert.Equal(FuzzyExpect.Of(FuzzyMatcher.WordStartQuality, "invoice", "BC-TEST invoices April", "invoices"), qualities[prefixNew]);
        Assert.Equal(FuzzyExpect.Of(FuzzyMatcher.OneTypoQuality, "invoice", "BC-TEST invoce sent", "invoce"), qualities[typoNew]);
    }

    [Fact]
    public void Query_FindsByTitle_AndSeesARetitledCard()
    {
        long zebra = Add("BC-TEST zebra", TimeSpan.FromMinutes(-1));
        long invoice = Add("BC-TEST invoice", TimeSpan.FromMinutes(-2));
        Assert.Equal([invoice], Ids(Fuzzy("invoce")));

        store.SetTitle(zebra, "Invoice for ACME");
        var found = Fuzzy("invoce");
        Assert.Equal([zebra, invoice], Ids(found));
        Assert.Equal(
            [
                FuzzyExpect.Of(FuzzyMatcher.OneTypoQuality, "invoce", "Invoice for ACME", "Invoice"),
                FuzzyExpect.Of(FuzzyMatcher.OneTypoQuality, "invoce", "BC-TEST invoice", "invoice"),
            ],
            found.Select(e => e.SearchQuality));

        store.SetTitle(zebra, null);
        Assert.Equal([invoice], Ids(Fuzzy("invoce")));
    }

    [Fact]
    public void Query_PagesAgree()
    {
        for (int i = 0; i < 12; i++)
        {
            Add((i % 3) switch { 0 => $"BC-TEST invoice {i}", 1 => $"BC-TEST invoce {i}", _ => $"BC-TEST other {i}" }, TimeSpan.FromMinutes(-i));
        }

        var whole = Ids(Fuzzy("invoice"));
        Assert.Equal(8, whole.Length);
        var paged = new List<long>();
        for (int offset = 0; offset < 12; offset += 3)
        {
            paged.AddRange(store.Query(FuzzyQuery("invoice") with { Offset = offset, Limit = 3 }, TestContext.Current.CancellationToken).Select(e => e.Id));
        }

        Assert.Equal(whole, paged);
    }

    [Fact]
    public void Query_KeepsTheSlice_WholeWord_AndLargestFirst()
    {
        long file = Add("BC-TEST log file", TimeSpan.FromMinutes(-3));
        long login = Add("BC-TEST login form with a much longer text", TimeSpan.FromMinutes(-2));
        long snake = Add("BC-TEST my_log entry", TimeSpan.FromMinutes(-1));

        Assert.Equal([snake, login, file], Ids(Fuzzy("log")).OrderByDescending(id => id).ToArray());
        Assert.Equal([file], Ids(store.Query(FuzzyQuery("log") with { SearchOptions = SearchOptions.Fuzzy | SearchOptions.WholeWord }, TestContext.Current.CancellationToken)));
        Assert.Empty(store.Query(FuzzyQuery("log") with { Filter = ClipFilter.Images }, TestContext.Current.CancellationToken));

        var group = store.CreateGroup("Work", Presentation.GroupIconCatalog.All[0].Glyph, TestData.Now);
        store.AddToGroup(login, group.Id, TestData.Now);
        Assert.Equal([login], Ids(store.Query(FuzzyQuery("log") with { GroupId = group.Id }, TestContext.Current.CancellationToken)));

        Assert.Equal(login, store.Query(FuzzyQuery("log") with { LargestFirst = true }, TestContext.Current.CancellationToken)[0].Id);

        // A query without FUZZ afterwards, on a pooled connection, is unaffected by FUZZ's functions.
        Assert.Equal(3, store.Query(new ClipQuery(), TestContext.Current.CancellationToken).Count);
    }

    [Fact]
    public void Query_Cancelled_KeepsItsType()
    {
        Add("BC-TEST invoice", TimeSpan.Zero);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => store.Query(FuzzyQuery("invoice"), cancelled.Token));
    }

    [Fact]
    public void QueryPrompts_RanksAndCarriesTheQuality()
    {
        store.IngestPrompts(Batch(
            Claude("BC-TEST fix the invoice export", TestData.Now.AddMinutes(-60), "k1"),
            Claude("BC-TEST fix the invoce typo", TestData.Now.AddMinutes(-1), "k2"),
            Claude("BC-TEST fix the invoice export", TestData.Now.AddMinutes(-30), "k3"),
            Claude("BC-TEST unrelated", TestData.Now, "k4")), long.MaxValue, writeCheckpoint: true, TestData.Now);

        var query = new PromptQuery { SearchText = "invoice", SearchOptions = SearchOptions.Fuzzy };
        var distinct = store.QueryPrompts(query, includeText: false, CancellationToken.None);
        Assert.Equal(["BC-TEST fix the invoice export", "BC-TEST fix the invoce typo"], distinct.Select(p => p.Preview));
        Assert.Equal(
            [
                FuzzyExpect.Text("invoice", "BC-TEST fix the invoice export", FuzzyMatcher.WholeWordQuality),
                FuzzyExpect.Of(FuzzyMatcher.OneTypoQuality, "invoice", "BC-TEST fix the invoce typo", "invoce"),
            ],
            distinct.Select(p => p.SearchQuality));
        Assert.Equal(2, distinct[0].Sends);

        var every = store.QueryPrompts(query with { Distinct = false }, includeText: false, CancellationToken.None);
        Assert.Equal(
            ["BC-TEST fix the invoice export", "BC-TEST fix the invoice export", "BC-TEST fix the invoce typo"],
            every.Select(p => p.Preview));

        // Without FUZZ the archive keeps its order and carries no quality.
        var plain = store.QueryPrompts(query with { SearchOptions = SearchOptions.None }, includeText: false, CancellationToken.None);
        Assert.Equal(["BC-TEST fix the invoice export"], plain.Select(p => p.Preview));
        Assert.Null(plain[0].SearchQuality);
    }

    [Fact]
    public void Memo_ForgetsARowThatChanged()
    {
        var memo = new SearchMemo("search");
        long stamp = SearchMemo.StampOf("text", "title");
        Assert.Equal(0.5, memo.Keep(1, stamp, 0.5));
        Assert.Equal(0.5, memo.Known(1, SearchMemo.StampOf("text", "title")));
        Assert.Null(memo.Known(1, SearchMemo.StampOf("text", "renamed")));
        Assert.Null(memo.Known(1, SearchMemo.StampOf("edited", "title")));
        Assert.Null(memo.Known(2, stamp));
    }

    private long Add(string text, TimeSpan offset)
    {
        var capture = TestData.Text(text, TestData.Now + offset);
        return store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: true)!.Entry.Id;
    }

    private static ClipQuery FuzzyQuery(string search, bool pinnedFirst = true) =>
        new() { SearchText = search, SearchOptions = SearchOptions.Fuzzy, PinnedFirst = pinnedFirst };

    private IReadOnlyList<ClipEntry> Fuzzy(string search, bool pinnedFirst = true) => store.Query(FuzzyQuery(search, pinnedFirst));

    private static void AssertSingle(long id, double quality, IReadOnlyList<ClipEntry> found)
    {
        var entry = Assert.Single(found);
        Assert.Equal(id, entry.Id);
        Assert.Equal(quality, entry.SearchQuality);
    }

    private static long[] Ids(IReadOnlyList<ClipEntry> entries) => entries.Select(e => e.Id).ToArray();

    private static PromptBatch Batch(params AgentPrompt[] prompts) => new()
    {
        Agent = PromptAgent.ClaudeCode,
        Kind = PromptSourceKind.ClaudeHistory,
        FileKey = "claude",
        Path = "BC-TEST",
        Checkpoint = new TailCheckpoint { Offset = 1, Length = 1 },
        Prompts = prompts,
    };

    private static AgentPrompt Claude(string text, DateTimeOffset at, string key) =>
        new(PromptSourceKind.ClaudeHistory, key, "s-1", null, at, text);
}
