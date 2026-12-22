using BetterClipboard.Core.Search;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

/// <summary>The quality FUZZ gives: a level, less a little for a longer word, less a little for a longer text.</summary>
internal static class FuzzyExpect
{
    public static double Word(double level, string word, string matched) =>
        FuzzyMatcher.WordQuality(level, FuzzyMatcher.Closeness(FuzzyFold.Fold(word).Length, FuzzyFold.Fold(matched).Length));

    public static double Text(string search, string text, params double[] words)
    {
        // The search's length as the matcher measures it: its folded, de-duplicated words and one space between each two.
        var folded = FuzzyMatcher.Create(search, wholeWord: false, null)!.Words;
        int query = folded.Sum(w => w.Length) + folded.Count - 1;
        return FuzzyMatcher.TextQuality(words.Min(), FuzzyMatcher.Closeness(query, FuzzyFold.Fold(text).Trim().Length));
    }

    public static double Of(double level, string search, string text, string matched) => Text(search, text, Word(level, search, matched));

    public static double Alternate(double reading) => FuzzyMatcher.AlternateBase + (FuzzyMatcher.AlternateSpan * reading);
}

public sealed class FuzzyMatcherTests
{
    [Theory]
    [InlineData("cafe", "Coffee at the Café")]
    [InlineData("café", "a cafe nearby")]
    [InlineData("CAFE", "café")]
    [InlineData("strasse", "Neue Straße 1")]
    [InlineData("uber", "Über alles")]
    [InlineData("naive", "a naïve plan")]
    [InlineData("file", "ﬁle")]
    [InlineData("abc", "ＡＢＣ")]
    [InlineData("don't", "I don’t know")]
    [InlineData("\"quoted\"", "say “quoted” now")]
    [InlineData("a-b", "a–b")]
    [InlineData("c:/x/y", @"C:\x\y")]
    [InlineData(@"src\app", "src/app")]
    [InlineData("σοφος", "ο σοφός")]
    [InlineData("ёлка", "Елка")]
    public void Fold_BothSides(string search, string text)
    {
        Assert.Equal(FuzzyExpect.Text(search, text, FuzzyMatcher.WholeWordQuality), Quality(search, text));
    }

    [Fact]
    public void Fold_HebrewFinalLetters()
    {
        Assert.Equal(FuzzyExpect.Of(FuzzyMatcher.WordStartQuality, "שלום", "שלומית כהן", "שלומית"), Quality("שלום", "שלומית כהן"));
        Assert.Equal(FuzzyExpect.Text("שלום", "שלום עולם", FuzzyMatcher.WholeWordQuality), Quality("שלום", "שלום עולם"));
    }

    [Fact]
    public void AsTyped_Levels()
    {
        Assert.Equal(FuzzyExpect.Text("log", "the log file", FuzzyMatcher.WholeWordQuality), Quality("log", "the log file"));
        Assert.Equal(FuzzyExpect.Of(FuzzyMatcher.WordStartQuality, "log", "login form", "login"), Quality("log", "login form"));
        Assert.Equal(FuzzyExpect.Of(FuzzyMatcher.WordStartQuality, "user", "getUserById", "getUserById"), Quality("user", "getUserById"));
        Assert.Equal(FuzzyExpect.Of(FuzzyMatcher.InsideQuality, "log", "catalog", "catalog"), Quality("log", "catalog"));

        // The best occurrence counts, wherever it is.
        Assert.Equal(FuzzyExpect.Text("log", "catalog and a log", FuzzyMatcher.WholeWordQuality), Quality("log", "catalog and a log"));
    }

    [Theory]
    [InlineData("colour", "the color red", FuzzyMatcher.OneTypoQuality, "color")]
    [InlineData("color", "the colour red", FuzzyMatcher.OneTypoQuality, "colour")]
    [InlineData("centre", "center of town", FuzzyMatcher.OneTypoQuality, "center")]
    [InlineData("organise", "organize it", FuzzyMatcher.OneTypoQuality, "organize")]
    [InlineData("recieve", "receive mail", FuzzyMatcher.OneTypoQuality, "receive")]
    [InlineData("acomodate", "accommodate", FuzzyMatcher.TwoTyposQuality, "accommodate")]
    [InlineData("clipbaord", "clipboard manager", FuzzyMatcher.OneTypoQuality, "clipboard")]
    [InlineData("colour", "colorful", FuzzyMatcher.OneTypoQuality, "colorful")]
    public void Typos_ForgivenByLength(string search, string text, double level, string matched)
    {
        Assert.Equal(FuzzyExpect.Of(level, search, text, matched), Quality(search, text));
    }

    [Fact]
    public void Typos_NotForShortWordsOrTheFirstLetter()
    {
        Assert.Equal(0, Quality("hte", "the end"));
        Assert.Equal(0, Quality("milk", "mile marker"));
        Assert.Equal(0, Quality("xolour", "colour"));
        Assert.Equal(0, Quality("accxmmxdxte", "accommodate"));
        Assert.Equal(0, Quality("zzzzzzzz", "accommodate"));
    }

    [Theory]
    [InlineData("foobar", "call foo_bar()", FuzzyMatcher.JoinedQuality, "foo_bar")]
    [InlineData("foobar", "the foo-bar thing", FuzzyMatcher.JoinedQuality, "foo-bar")]
    [InlineData("foobar", "foo bar", FuzzyMatcher.JoinedQuality, "foo bar")]
    [InlineData("foo_bar", "fooBar", FuzzyMatcher.JoinedQuality, "fooBar")]
    [InlineData("e-mail", "email me", FuzzyMatcher.JoinedQuality, "email")]
    [InlineData("foobar", "fooBar()", FuzzyMatcher.WholeWordQuality, "fooBar")]
    [InlineData("gubi", "GetUserById(42)", FuzzyMatcher.HumpsQuality, "GetUserById")]
    [InlineData("gubi", "get_user_by_id", FuzzyMatcher.HumpsQuality, "get_user_by_id")]
    [InlineData("bcl", "BetterClipboard", FuzzyMatcher.HumpsQuality, "BetterClipboard")]
    [InlineData("xpar", "XMLParser", FuzzyMatcher.HumpsQuality, "XMLParser")]
    [InlineData("clpbrd", "my clipboard", FuzzyMatcher.InOrderQuality, "clipboard")]
    [InlineData("cnfg", "config.json", FuzzyMatcher.InOrderQuality, "config")]
    public void Abbreviations(string search, string text, double level, string matched)
    {
        Assert.Equal(FuzzyExpect.Of(level, search, text, matched), Quality(search, text));
    }

    [Fact]
    public void Abbreviations_StayClose()
    {
        Assert.Equal(0, Quality("clpbrd", "clip the board"));
        Assert.Equal(0, Quality("cfg", "cxxxxxxxxxxxxxxxxxxxxxxfg"));
        Assert.Equal(0, Quality("gubi", "get user by id"));
        Assert.Equal(0, Quality("gu", "get user"));
    }

    [Theory]
    [InlineData("kathryn", "Catherine Zeta", "Catherine")]
    [InlineData("filip", "Philip", "Philip")]
    [InlineData("fotograf", "a photograph", "photograph")]
    public void SoundsAlike(string search, string text, string matched)
    {
        Assert.Equal(FuzzyExpect.Of(FuzzyMatcher.SoundsAlikeQuality, search, text, matched), Quality(search, text));
        Assert.Equal(FuzzyExpect.Of(FuzzyMatcher.OneTypoQuality, "smyth", "John Smith", "Smith"), Quality("smyth", "John Smith"));
    }

    [Fact]
    public void SoundsAlike_WholeWordsAndLongKeysOnly()
    {
        Assert.Equal(0, Quality("kathryn", "catherinewheel"));
        Assert.Equal(0, Quality("nite", "good night"));
    }

    [Fact]
    public void SeveralWords_WeakestCounts()
    {
        var colour = FuzzyExpect.Word(FuzzyMatcher.OneTypoQuality, "colour", "color");
        Assert.Equal(
            FuzzyExpect.Text("john colour", "John's colour", FuzzyMatcher.WholeWordQuality, FuzzyMatcher.WholeWordQuality),
            Quality("john colour", "John's colour"));
        Assert.Equal(
            FuzzyExpect.Text("john colour", "John's color", FuzzyMatcher.WholeWordQuality, colour),
            Quality("john colour", "John's color"));
        Assert.Equal(
            FuzzyExpect.Text("kathryn colour", "Catherine's color", FuzzyExpect.Word(FuzzyMatcher.SoundsAlikeQuality, "kathryn", "Catherine"), colour),
            Quality("kathryn colour", "Catherine's color"));
        Assert.Equal(0, Quality("john paul", "John's colour"));

        // A search of several words is as long as its words and the spaces between them: a card that is exactly it loses nothing.
        Assert.Equal(FuzzyMatcher.WholeWordQuality, Quality("unit test", "Unit Test"));
    }

    [Fact]
    public void WholeWord_AtEveryLevel()
    {
        Assert.Equal(0, Quality("log", "login form", wholeWord: true));
        Assert.Equal(FuzzyExpect.Text("log", "a log", FuzzyMatcher.WholeWordQuality), Quality("log", "a log", wholeWord: true));
        Assert.Equal(0, Quality("colour", "colorful", wholeWord: true));
        Assert.Equal(FuzzyExpect.Of(FuzzyMatcher.OneTypoQuality, "colour", "a color", "color"), Quality("colour", "a color", wholeWord: true));
        Assert.Equal(0, Quality("log", "my_log", wholeWord: true));
    }

    [Fact]
    public void Alternates_WrongLayout()
    {
        var hebrew = FuzzyMatcher.Create("akuo", wholeWord: false, ["שלום"])!;
        Assert.Equal(
            FuzzyExpect.Alternate(FuzzyExpect.Text("שלום", "שלום לכולם", FuzzyMatcher.WholeWordQuality)),
            hebrew.Quality("שלום לכולם"));
        Assert.Equal(
            FuzzyExpect.Text("akuo", "akuo is a word here", FuzzyMatcher.WholeWordQuality),
            hebrew.Quality("akuo is a word here"));
        Assert.Equal(0, hebrew.Quality("nothing"));

        // A reading that is the whole text loses nothing to length: the most an alternate gets.
        Assert.Equal(FuzzyExpect.Alternate(FuzzyMatcher.WholeWordQuality), hebrew.Quality("שלום"));

        var russian = FuzzyMatcher.Create("ghbdtn vbh", wholeWord: false, ["привет мир"])!;
        Assert.Equal(
            FuzzyExpect.Alternate(FuzzyExpect.Text("привет мир", "Привет, мир!", FuzzyMatcher.WholeWordQuality, FuzzyMatcher.WholeWordQuality)),
            russian.Quality("Привет, мир!"));

        // An alternate found at a word's start, not as a whole word, ranks a little lower, still above sounds alike.
        double start = hebrew.Quality("שלומי");
        Assert.True(start < FuzzyMatcher.AlternateBase + FuzzyMatcher.AlternateSpan);
        Assert.True(start > FuzzyMatcher.SoundsAlikeQuality);
    }

    [Fact]
    public void Blank_IsNoSearch_EmptyNeverMatches()
    {
        Assert.Null(FuzzyMatcher.Create("   ", false, null));
        Assert.Null(FuzzyMatcher.Create("\u200B\u200D", false, null));
        var matcher = FuzzyMatcher.Create("abc", false, null)!;
        Assert.Equal(0, matcher.Quality(null));
        Assert.Equal(0, matcher.Quality(string.Empty));
        Assert.Equal(["abc"], matcher.Words);
    }

    [Fact]
    public void Punctuation_AsTyped()
    {
        Assert.Equal(FuzzyExpect.Text("->", "a -> b", FuzzyMatcher.WholeWordQuality), Quality("->", "a -> b"));
        Assert.Equal(0, Quality("=>", "a -> b"));
    }

    [Fact]
    public void Length_CloserIsBetter_TheOwnersExample()
    {
        string[] best =
        [
            "test",
            "test suite",
            "tests",
            "Run the unit test suite before every release, then tag the build and publish the notes.",
            "testing",
            "testament",
            "contest",
            "The testament of the last release notes was long, and every reader skipped most of it.",
        ];

        var qualities = best.Select(text => Quality("test", text)).ToArray();
        Assert.Equal(FuzzyMatcher.WholeWordQuality, qualities[0]);
        for (int i = 1; i < best.Length; i++)
        {
            Assert.True(qualities[i] < qualities[i - 1], $"\"{best[i]}\" ({qualities[i]}) must come after \"{best[i - 1]}\" ({qualities[i - 1]})");
            Assert.Equal(2, SearchRanking.PartOf(qualities[i]));
        }
    }

    [Fact]
    public void Length_TheClosestWordCounts()
    {
        Assert.Equal(FuzzyExpect.Of(FuzzyMatcher.InsideQuality, "log", "logarithmically blog", "blog"), Quality("log", "logarithmically blog"));
        Assert.Equal(FuzzyExpect.Of(FuzzyMatcher.InsideQuality, "log", "catalogue and catalog", "catalog"), Quality("log", "catalogue and catalog"));
        Assert.Equal(
            FuzzyExpect.Of(FuzzyMatcher.InOrderQuality, "clpbrd", "clipboardmanager clipboard", "clipboard"),
            Quality("clpbrd", "clipboardmanager clipboard"));
        Assert.Equal(FuzzyExpect.Text("colours", "colour s", FuzzyMatcher.OneTypoQuality), Quality("colours", "colour s"));
    }

    [Fact]
    public void Length_TheShorterCardCounts()
    {
        Assert.Equal(FuzzyMatcher.WholeWordQuality, Quality("test", "  test \n"));
        Assert.Equal(FuzzyExpect.Text("test", "a test", FuzzyMatcher.WholeWordQuality), Quality("test", "a test"));
        Assert.True(Quality("test", "a test") > Quality("test", "a test here"));
    }

    [Fact]
    public void Length_StaysWithinItsPart()
    {
        double rooms = FuzzyMatcher.WordLengthRoom + FuzzyMatcher.TextLengthRoom;
        double lowestClose = FuzzyMatcher.InOrderQuality - rooms;
        Assert.True(FuzzyMatcher.InsideQuality - rooms >= SearchRanking.AsTypedFloor);
        Assert.True(lowestClose >= SearchRanking.CloseFloor);
        Assert.True(FuzzyExpect.Alternate(lowestClose) > FuzzyMatcher.SoundsAlikeQuality);
        Assert.True(FuzzyExpect.Alternate(FuzzyMatcher.WholeWordQuality) < SearchRanking.CloseFloor);
        Assert.True(FuzzyMatcher.WordQuality(FuzzyMatcher.OneTypoQuality, closeness: 0) > FuzzyMatcher.TwoTyposQuality);

        string huge = new('x', 5000);
        Assert.InRange(Quality("ab", huge + "ab" + huge), SearchRanking.AsTypedFloor, FuzzyMatcher.InsideQuality);
        Assert.InRange(Quality("clpbrd", "clipboard" + huge), SearchRanking.CloseFloor, FuzzyMatcher.InOrderQuality);
    }

    [Fact]
    public void SearchMatcher_Delegates()
    {
        var fuzzy = SearchMatcher.Create("CAFE", SearchOptions.Fuzzy | SearchOptions.MatchCase | SearchOptions.Regex)!;
        Assert.True(fuzzy.IsFuzzy);
        Assert.True(fuzzy.IsMatch("café", TestContext.Current.CancellationToken));
        Assert.Equal(FuzzyMatcher.WholeWordQuality, fuzzy.Quality("café", TestContext.Current.CancellationToken));

        var classic = SearchMatcher.Create("cafe", SearchOptions.WholeWord)!;
        Assert.False(classic.IsFuzzy);
        Assert.Equal(1, classic.Quality("a cafe", TestContext.Current.CancellationToken));
        Assert.Equal(0, classic.Quality("a café", TestContext.Current.CancellationToken));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => fuzzy.Quality("café", cancelled.Token));
    }

    [Theory]
    [InlineData("smith", "SM0")]
    [InlineData("smyth", "SM0")]
    [InlineData("kathryn", "K0RN")]
    [InlineData("catherine", "K0RN")]
    [InlineData("knight", "NT")]
    [InlineData("wright", "RT")]
    [InlineData("phone", "FN")]
    [InlineData("science", "SNS")]
    [InlineData("school", "SKL")]
    [InlineData("church", "XRX")]
    [InlineData("judge", "JJ")]
    [InlineData("lamb", "LM")]
    [InlineData("xavier", "SFR")]
    [InlineData("box", "BKS")]
    [InlineData("white", "WT")]
    [InlineData("nation", "NXN")]
    [InlineData("bigger", "BKR")]
    [InlineData("aero", "ER")]
    [InlineData("sign", "SN")]
    public void Metaphone_Keys(string word, string key)
    {
        Assert.Equal(key, Metaphone.Encode(word));
        Assert.True(Metaphone.Matches(word, key));
        Assert.False(Metaphone.Matches(word, key + "X"));
        Assert.False(Metaphone.Matches(word, key[..^1]));
    }

    private static double Quality(string search, string text, bool wholeWord = false) =>
        FuzzyMatcher.Create(search, wholeWord, null)!.Quality(text);
}

public sealed class SearchRankingTests
{
    [Fact]
    public void Parts_ThenPins_ThenSteps_ThenTime()
    {
        var now = TestData.Now;
        var ranking = new SearchRanking(pinnedFirst: true);
        long[] order =
        [
            ranking.Key(0.91, true, now.AddDays(-400)), // part 2, pinned: before every unpinned match found as typed
            ranking.Key(1.0, false, now.AddDays(-300)), // step 50: the card that is the search, whatever its age
            ranking.Key(0.99, false, now), // step 49
            ranking.Key(0.98, false, now.AddDays(-1)), // step 49 too: after the newer one
            ranking.Key(0.95, false, now), // step 47
            ranking.Key(0.85, true, now.AddDays(-400)), // part 1, pinned
            ranking.Key(0.78, false, now),
            ranking.Key(0.5, true, now), // part 0
        ];

        for (int i = 1; i < order.Length; i++)
        {
            Assert.True(order[i - 1] > order[i], $"rank {i}");
        }

        var noPins = new SearchRanking(pinnedFirst: false);
        Assert.True(noPins.Key(0.85, false, now) > noPins.Key(0.85, true, now.AddDays(-1)));
        Assert.True(noPins.Key(1.0, false, now.AddDays(-300)) > noPins.Key(0.91, true, now));
    }

    [Fact]
    public void Order_WeighsTheLength_ThenTheAge()
    {
        var matcher = FuzzyMatcher.Create("test", wholeWord: false, null)!;
        var ranking = new SearchRanking(pinnedFirst: true);
        (string Text, double Days)[] cards = [("test", 30), ("test suite", 3), ("tests", 1), ("testing", 0.5), ("testament", 2)];

        Assert.Equal(["test", "tests", "test suite", "testing", "testament"],
            cards.OrderByDescending(card => ranking.Key(matcher.Quality(card.Text), pinned: false, TestData.Now.AddDays(-card.Days))).Select(card => card.Text));
    }

    [Fact]
    public void Keys_AreOrderedAtAnyTime()
    {
        var ranking = new SearchRanking(pinnedFirst: true);
        foreach (var time in new[] { DateTimeOffset.MinValue, TestData.Now, DateTimeOffset.MaxValue })
        {
            foreach (double quality in new[] { double.NaN, 0.01, 0.5, 0.78, 0.85, 1.0 })
            {
                Assert.True(ranking.Key(quality, true, time) > ranking.Key(quality, false, time));
                Assert.True(ranking.Key(quality, false, time) >= 0);
            }
        }

        Assert.True(ranking.Key(1.0, false, DateTimeOffset.MinValue) > ranking.Key(0.85, false, DateTimeOffset.MaxValue));
    }
}
