using BetterClipboard.Core.Content;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Search;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class PinyinSearchTests : IDisposable
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Table_CoversTheIdeographs_WithTonelessReadings()
    {
        int unified = Enumerable.Range(0x4E00, 0x5200).Count(code => PinyinTable.ReadingsOf((char)code) is not null);
        int extensionA = Enumerable.Range(0x3400, 0x19C0).Count(code => PinyinTable.ReadingsOf((char)code) is not null);
        Assert.True(unified > 20_000, $"unified: {unified}");
        Assert.True(extensionA > 5_000, $"extension A: {extensionA}");
        Assert.Contains("xing", PinyinTable.ReadingsOf('行')!);
        Assert.Contains("hang", PinyinTable.ReadingsOf('行')!);
        Assert.Contains("lv", PinyinTable.ReadingsOf('绿')!);
        Assert.Contains("lu", PinyinTable.ReadingsOf('绿')!);
        Assert.Null(PinyinTable.ReadingsOf('a'));
        Assert.All(Enumerable.Range(0x4E00, 0x5200).Select(code => PinyinTable.ReadingsOf((char)code)).OfType<string[]>().SelectMany(r => r),
            reading => Assert.Matches("^[a-z]+$", reading));
        Assert.All(Enumerable.Range(0, PinyinMatcher.FirstHanChar), code => Assert.Null(PinyinTable.ReadingsOf((char)code)));
    }

    [Theory]
    [InlineData("zhongguo", "中国", true)]
    [InlineData("zg", "中国", true)]
    [InlineData("zhongg", "中国", true)]
    [InlineData("zhonggu", "中国", true)]
    [InlineData("zhong", "中国", true)]
    [InlineData("guo", "中国", true)]
    [InlineData("ZG", "中国", true)]
    [InlineData("z", "中国", true)]
    [InlineData("zhong g", "中国", true)]
    [InlineData("zg 2026", "中国 2026", true)]
    [InlineData("zhong x", "中国", false)]
    [InlineData("gz", "中国", false)]
    [InlineData("zhongguoo", "中国", false)]
    [InlineData("zhongh", "中国", false)]
    [InlineData("zhongguo2", "中国", false)]
    [InlineData("yinhang", "银行", true)]
    [InlineData("yinxing", "银行", true)]
    [InlineData("yh", "银行", true)]
    [InlineData("lv", "绿", true)]
    [InlineData("lu", "绿", true)]
    [InlineData("nv", "女", true)]
    [InlineData("nu", "女", true)]
    [InlineData("lvse", "绿色", true)]
    [InlineData("lus", "绿色", true)]
    [InlineData("dd2026", "订单2026", true)]
    [InlineData("dd2026", "我的订单2026已发货", true)]
    [InlineData("dd2025", "订单2026", false)]
    [InlineData("hw", "hello world", false)]
    [InlineData("hello", "hello world", true)]
    [InlineData("zg", "zhongguo", false)]
    public void Words_SpellHanCharacters(string search, string text, bool expected) => Assert.Equal(expected, Matches(search, SearchOptions.Pinyin, text));

    [Theory]
    [InlineData("zg", SearchOptions.None, "中国", false)]
    [InlineData("zg", SearchOptions.WholeWord, "中国", false)]
    [InlineData("zg", SearchOptions.Pinyin | SearchOptions.Regex, "中国", false)]
    [InlineData("zg", SearchOptions.Pinyin | SearchOptions.WholeWord, "see 中国, ok", true)]
    [InlineData("zg", SearchOptions.Pinyin | SearchOptions.WholeWord, "中国", true)]
    [InlineData("zg", SearchOptions.Pinyin | SearchOptions.WholeWord, "中国人", false)]
    [InlineData("zg", SearchOptions.Pinyin | SearchOptions.WholeWord, "a中国", false)]
    [InlineData("ZG", SearchOptions.Pinyin | SearchOptions.MatchCase, "中国", false)]
    [InlineData("zg", SearchOptions.Pinyin | SearchOptions.MatchCase, "中国", true)]
    public void Toggles_ChangeWhatSpellsHan(string search, SearchOptions options, string text, bool expected) =>
        Assert.Equal(expected, Matches(search, options, text));

    [Fact]
    public void HasPinyinTerms_OnlyForPinyinWordsOfAPlainSearch()
    {
        Assert.False(SearchMatcher.Create("zg", SearchOptions.Pinyin | SearchOptions.Fuzzy)!.HasPinyinTerms);
        Assert.False(Matcher("zg", SearchOptions.None).HasPinyinTerms);
        Assert.True(Matcher("zg").HasPinyinTerms);
        Assert.False(Matcher("中国").HasPinyinTerms);
    }

    [Fact]
    public void LongTexts_AreScannedUpToTheCeiling()
    {
        var filler = new string('x', PinyinMatcher.MaxScanChars);
        Assert.False(PinyinMatcher.Contains(filler + "中国", "zg"));
        Assert.True(PinyinMatcher.Contains("中国" + filler, "zg"));
        Assert.True(PinyinMatcher.Contains(new string('x', PinyinMatcher.MaxScanChars - 2) + "中国", "zg"));
        Assert.False(PinyinMatcher.Contains("中国", new string('z', PinyinMatcher.MaxWordLength + 1)));
    }

    [Fact]
    public void Spans_ReportTheMatchedCharacters()
    {
        Assert.Equal([new TextSpan(2, 2)], PinyinMatcher.Spans("a 中国 b", "zg"));
        Assert.Equal([new TextSpan(0, 1), new TextSpan(2, 1)], PinyinMatcher.Spans("中国中", "zhong"));
        Assert.Equal([new TextSpan(1, 6)], PinyinMatcher.Spans("x订单2026y", "dd2026"));
        Assert.Empty(PinyinMatcher.Spans("hello world", "hello"));
    }

    [Fact]
    public void DirectMatch_IsWhatTheWordsSayAsTyped()
    {
        var matcher = Matcher("zg");
        Assert.True(matcher.IsDirectMatch("the zg file"));
        Assert.False(matcher.IsDirectMatch("中国"));
        Assert.True(matcher.IsMatch("中国", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Prefilter_SkipsPinyinWords()
    {
        AssertPrefilter(null, [], SearchQueryBuilder.BuildPrefilter("zhongguo", SearchOptions.Pinyin));
        AssertPrefilter(null, [], SearchQueryBuilder.BuildPrefilter("zg dd2026", SearchOptions.Pinyin));
        AssertPrefilter("\"zhongguo\"", [], SearchQueryBuilder.BuildPrefilter("zhongguo", SearchOptions.WholeWord));
        AssertPrefilter(null, ["%中%"], SearchQueryBuilder.BuildPrefilter("zg 中", SearchOptions.Pinyin));
        AssertPrefilter("\"2026\"", [], SearchQueryBuilder.BuildPrefilter("dd 2026", SearchOptions.Pinyin));
        AssertPrefilter("\"foo-bar\"", [], SearchQueryBuilder.BuildPrefilter("foo-bar", SearchOptions.Pinyin));
    }

    [Fact]
    public void Store_FindsByPinyin_AndRanksItBelowDirectMatches()
    {
        var store = new ClipStore(temp.DatabasePath);
        store.Initialize();
        long Add(string text, int minutes)
        {
            var capture = TestData.Text(text, TestData.Now.AddMinutes(minutes));
            return store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: true)!.Entry.Id;
        }

        Add("zg notes", -30);
        Add("中国人民", -1);
        Add("订单2026", 0);
        Add("nothing here", 1);
        Add("a zg b", -40);

        IReadOnlyList<string> Find(string search, SearchOptions options) =>
            [.. store.Query(new ClipQuery { SearchText = search, SearchOptions = options }).Select(e => e.Preview)];

        Assert.Equal(["zg notes", "a zg b", "中国人民"], Find("zg", SearchOptions.Pinyin));
        Assert.Equal(["zg notes", "a zg b"], Find("zg", SearchOptions.None));
        Assert.Equal(["订单2026"], Find("dd2026", SearchOptions.Pinyin));
        Assert.Equal(["订单2026"], Find("dd 2026", SearchOptions.Pinyin));
        Assert.Empty(Find("dd2026", SearchOptions.None));
        Assert.Equal(["中国人民"], Find("zhongguo rm", SearchOptions.Pinyin));
    }

    [Fact]
    public void Setting_DefaultsOn() => Assert.True(new AppSettings().SearchPinyin);

    private static bool Matches(string search, SearchOptions options, string text) =>
        Matcher(search, options).IsMatch(text, TestContext.Current.CancellationToken);

    private static SearchMatcher Matcher(string search, SearchOptions options = SearchOptions.Pinyin) =>
        SearchMatcher.Create(search, options) ?? throw new InvalidOperationException("Blank search.");

    private static void AssertPrefilter(string? fts, string[] likes, (string? Fts, IReadOnlyList<string> Likes) actual)
    {
        Assert.Equal(fts, actual.Fts);
        Assert.Equal(likes, actual.Likes);
    }
}
