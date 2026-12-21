using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Search;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class PinyinFuzzTests : IDisposable
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly ClipStore store;

    public PinyinFuzzTests()
    {
        store = new ClipStore(temp.DatabasePath);
        store.Initialize();
    }

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Ranking_PinyinIsBelowEveryOtherLevel()
    {
        double pinyin = FuzzyMatcher.Create("zg", false, null, pinyin: true)!.Quality("中国");
        Assert.True(pinyin > 0);

        double asTyped = FuzzyMatcher.Create("zg", false, null, pinyin: true)!.Quality("zg");
        double typo = FuzzyMatcher.Create("color", false, null, pinyin: true)!.Quality("colour");
        double inOrder = FuzzyMatcher.Create("clpbrd", false, null, pinyin: true)!.Quality("clipboard");
        double sounds = FuzzyMatcher.Create("smyth", false, null, pinyin: true)!.Quality("Smith");
        double layout = FuzzyMatcher.Create("akuo", false, ["שלום"], pinyin: true)!.Quality("שלום");
        foreach (double other in new[] { asTyped, typo, inOrder, sounds, layout })
        {
            Assert.True(other > pinyin, $"{other} vs {pinyin}");
        }

        Assert.True(layout >= FuzzyMatcher.AlternateBase);
        Assert.True(FuzzyMatcher.PinyinQuality < FuzzyMatcher.AlternateBase);
        Assert.Equal(SearchRanking.PartOf(layout), SearchRanking.PartOf(pinyin));
    }

    [Fact]
    public void Levels_PinyinOnlyWhenNothingBetterMatches()
    {
        var with = FuzzyMatcher.Create("zg", false, null, pinyin: true)!;
        var without = FuzzyMatcher.Create("zg", false, null)!;
        Assert.Equal(without.Quality("zg 中国"), with.Quality("zg 中国"));
        Assert.Equal(0, without.Quality("中国"));
        Assert.Equal(0, with.Quality("china"));

        double mixed = FuzzyMatcher.Create("zg big", false, null, pinyin: true)!.Quality("中国 big");
        Assert.InRange(mixed, 0.0001, FuzzyMatcher.PinyinQuality);
        Assert.Equal(0, FuzzyMatcher.Create("zg big", false, null, pinyin: true)!.Quality("中国 small"));
    }

    [Theory]
    [InlineData("zg", "中国")]
    [InlineData("zhongg", "中国")]
    [InlineData("zhongguo", "中国")]
    [InlineData("zhong g", "中国")]
    [InlineData("zhongguorenmin", "中国人民")]
    [InlineData("dd2026", "订单2026")]
    public void Words_SpellHan_WithFuzzOnAndOff(string search, string text)
    {
        Assert.True(Matches(search, SearchOptions.Fuzzy | SearchOptions.Pinyin, text));
        Assert.True(Matches(search, SearchOptions.Pinyin, text));
        Assert.False(Matches(search, SearchOptions.Fuzzy, text));
        Assert.False(Matches(search, SearchOptions.None, text));
        Assert.False(Matches(search + "x", SearchOptions.Fuzzy | SearchOptions.Pinyin, text));
    }

    [Fact]
    public void Fuzz_WholeWord()
    {
        var options = SearchOptions.Fuzzy | SearchOptions.Pinyin | SearchOptions.WholeWord;
        Assert.False(Matches("zg", options, "中国人"));
        Assert.True(Matches("zg", options, "中国 人"));
    }

    [Fact]
    public void MemoKey_DependsOnPinyin()
    {
        var on = ClipStore.FuzzySearchKey("zg", SearchOptions.Fuzzy | SearchOptions.Pinyin, null);
        var off = ClipStore.FuzzySearchKey("zg", SearchOptions.Fuzzy, null);
        Assert.NotEqual(on, off);
        Assert.Equal(on, ClipStore.FuzzySearchKey("zg", SearchOptions.Fuzzy | SearchOptions.Pinyin | SearchOptions.FuzzyBlend, null));
    }

    [Fact]
    public void Store_SwitchingPinyin_NeverServesStaleResults()
    {
        long han = Add("中国人民", 0);
        long latin = Add("zg notes", -1);

        IReadOnlyList<long> Find(SearchOptions options) =>
            [.. store.Query(new ClipQuery { SearchText = "zg", SearchOptions = SearchOptions.Fuzzy | options }, TestContext.Current.CancellationToken).Select(e => e.Id)];

        for (int round = 0; round < 3; round++)
        {
            Assert.Equal([latin], Find(SearchOptions.None));
            Assert.Equal(new[] { latin, han }.Order(), Find(SearchOptions.Pinyin).Order());
            Assert.Equal([latin], Find(SearchOptions.None));
        }

        var ranked = store.Query(new ClipQuery { SearchText = "zg", SearchOptions = SearchOptions.Fuzzy | SearchOptions.Pinyin }, TestContext.Current.CancellationToken);
        Assert.Equal([latin, han], ranked.Select(e => e.Id));
        Assert.True(ranked[0].SearchQuality > ranked[1].SearchQuality);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TitlesOnly_IgnoresPinyinTitleHits(bool fuzzy)
    {
        var options = SearchOptions.Pinyin | (fuzzy ? SearchOptions.Fuzzy : SearchOptions.None);
        long text = Add("BC-TEST zg notes", 0);
        long pinyinTitled = Add("BC-TEST something else", -1);
        store.SetTitle(pinyinTitled, new CardTitle("中国", TitlePlace.Start, HidesSource: false));

        IReadOnlyList<ClipEntry> Find() =>
            store.Query(new ClipQuery { SearchText = "zg", SearchOptions = options, TitleMatchesOnly = true }, TestContext.Current.CancellationToken);

        var found = Find();
        Assert.Equal([text, pinyinTitled], found.Select(e => e.Id).Order());
        Assert.All(found, e => Assert.False(e.FoundByTitle));

        long directTitled = Add("BC-TEST third", -2);
        store.SetTitle(directTitled, new CardTitle("zg report", TitlePlace.Start, HidesSource: false));
        var byTitle = Find();
        Assert.Contains(directTitled, byTitle.Select(e => e.Id));
        Assert.DoesNotContain(text, byTitle.Select(e => e.Id));
        Assert.All(byTitle, e => Assert.True(e.FoundByTitle));
    }

    [Fact]
    public void PinyinPrefilter_OnlyForPinyinWords()
    {
        Assert.Null(SearchQueryBuilder.BuildPinyinPrefilter("zg", SearchOptions.None, "t", "i", "f", "$p"));
        Assert.Null(SearchQueryBuilder.BuildPinyinPrefilter("zg", SearchOptions.Pinyin | SearchOptions.Regex, "t", "i", "f", "$p"));
        Assert.Null(SearchQueryBuilder.BuildPinyinPrefilter("中", SearchOptions.Pinyin, "t", "i", "f", "$p"));
        var (sql, parameters) = SearchQueryBuilder.BuildPinyinPrefilter("zhongguo 中 zg", SearchOptions.Pinyin, "t", "i", "f", "$p")!.Value;
        Assert.StartsWith("(length(CAST(t AS BLOB)) > length(t) OR (", sql, StringComparison.Ordinal);
        Assert.Equal("\"zhongguo\"", parameters["$pFts"]);
        Assert.Equal("%zg%", parameters["$pLike0"]);
    }

    [Theory]
    [InlineData("zg", SearchOptions.Pinyin)]
    [InlineData("Zg", SearchOptions.Pinyin | SearchOptions.MatchCase)]
    [InlineData("zhongguo", SearchOptions.Pinyin)]
    [InlineData("zhong g", SearchOptions.Pinyin)]
    [InlineData("zg notes", SearchOptions.Pinyin)]
    [InlineData("notes", SearchOptions.Pinyin)]
    [InlineData("dd2026", SearchOptions.Pinyin)]
    [InlineData("zg", SearchOptions.Pinyin | SearchOptions.WholeWord)]
    [InlineData("notes 中", SearchOptions.Pinyin)]
    [InlineData("zg", SearchOptions.None)]
    public void Prefilter_NeverDropsAMatch(string search, SearchOptions options)
    {
        string[] texts =
        [
            "zg notes", "ZG notes", "a zg b", "notes only", "nothing here", "中国人民", "中国 notes", "订单2026", "dd2026 order",
            "订单 2026 notes", "中", "Zhongguo notes 中国", "xyz 银行", "plain latin text with zhongguo in it", "zhong guo",
        ];
        var ids = new Dictionary<long, string>();
        for (int i = 0; i < texts.Length; i++)
        {
            ids[Add(texts[i], -i)] = texts[i];
        }

        var matcher = SearchMatcher.Create(search, options)!;
        var expected = texts.Where(text => matcher.IsMatch(text)).Order().ToArray();
        var actual = store.Query(new ClipQuery { SearchText = search, SearchOptions = options }, TestContext.Current.CancellationToken)
            .Select(e => ids[e.Id]).Order().ToArray();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void MatchSpans_ForEveryKindOfSearch()
    {
        static IReadOnlyList<(int, int)> Spans(string search, SearchOptions options, string text) =>
            [.. SearchMatcher.Create(search, options)!.MatchSpans(text).Select(s => (s.Start, s.Length))];

        Assert.Equal([(0, 3), (8, 3)], Spans("foo", SearchOptions.None, "Foo bar foo"));
        Assert.Equal([(7, 3)], Spans("foo", SearchOptions.WholeWord, "foobar foo"));
        Assert.Equal([(8, 3)], Spans("foo", SearchOptions.MatchCase, "Foo bar foo"));
        Assert.Equal([(0, 3)], Spans("ab bc", SearchOptions.None, "abc"));
        Assert.Equal([(3, 3), (8, 3)], Spans("b.r", SearchOptions.Regex, "a\r\nbar\r\nbzr"));
        Assert.Empty(Spans("a*", SearchOptions.Regex, "xyz"));
        Assert.Equal([(10, 7)], Spans("munchen", SearchOptions.Fuzzy, "Grüße aus München"));
        Assert.Empty(Spans("invoce", SearchOptions.Fuzzy, "an invoice"));
        Assert.Equal([(2, 2)], Spans("zhongguo", SearchOptions.Pinyin, "我爱中国"));
        Assert.Equal([(0, 2)], Spans("zg", SearchOptions.Fuzzy | SearchOptions.Pinyin, "中国 big"));
        Assert.Empty(Spans("zg", SearchOptions.Fuzzy, "中国 big"));
        Assert.Empty(SearchMatcher.Create("foo", SearchOptions.None)!.MatchSpans(null));
    }

    private static bool Matches(string search, SearchOptions options, string text) =>
        SearchMatcher.Create(search, options)!.IsMatch(text, TestContext.Current.CancellationToken);

    private long Add(string text, int minutes)
    {
        var capture = TestData.Text(text, TestData.Now.AddMinutes(minutes));
        return store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: true)!.Entry.Id;
    }
}
