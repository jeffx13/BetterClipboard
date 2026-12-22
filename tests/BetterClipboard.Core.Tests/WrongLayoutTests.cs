using BetterClipboard.Core.Search;

namespace BetterClipboard.Core.Tests;

public sealed class WrongLayoutTests
{
    private const string EnglishKeys = "qwertyuiop[]asdfghjkl;'zxcvbnm,./";

    private const string HebrewKeys = "/'קראטוןםפ][שדגכעיחלךף,זסבהנמצתץ.";

    private const string RussianKeys = "йцукенгшщзхъфывапролджэячсмитьбю.";

    private static readonly FakeLayout English = new(EnglishKeys);
    private static readonly FakeLayout Hebrew = new(HebrewKeys);
    private static readonly FakeLayout Russian = new(RussianKeys);

    [Fact]
    public void Alternates_BothWays()
    {
        Assert.Equal(["שלום"], WrongLayout.Alternates("akuo", [English, Hebrew]));
        Assert.Equal(["akuo"], WrongLayout.Alternates("שלום", [English, Hebrew]));
        Assert.Equal(["привет"], WrongLayout.Alternates("ghbdtn", [English, Russian]));
        Assert.Equal(["ghbdtn"], WrongLayout.Alternates("привет", [English, Russian]));
    }

    [Fact]
    public void Alternates_EveryOtherLayout()
    {
        Assert.Equal(["עינגאמ", "привет"], WrongLayout.Alternates("ghbdtn", [English, Hebrew, Russian]));

        // Spaces and digits are typed with the same keys everywhere: the words around them still change.
        Assert.Equal(["שלום 2"], WrongLayout.Alternates("akuo 2", [English, Hebrew]));
    }

    [Fact]
    public void Alternates_NothingToRead()
    {
        Assert.Empty(WrongLayout.Alternates("akuo", [English]));
        Assert.Empty(WrongLayout.Alternates("  ", [English, Hebrew]));
        Assert.Empty(WrongLayout.Alternates(null, [English, Hebrew]));
        Assert.Empty(WrongLayout.Alternates(new string('a', WrongLayout.MaxLength + 1), [English, Hebrew]));
        Assert.Empty(WrongLayout.Alternates("日本", [English, Hebrew]));
    }

    [Fact]
    public void Alternates_KeepsUntypedKeys_DropsTheSearch()
    {
        var sparse = new FakeLayout("qw"); // types only two keys: every other key types nothing
        Assert.Equal(["wq-x"], WrongLayout.Alternates("qw-x", [English, new FakeLayout("wq")]));
        Assert.Empty(WrongLayout.Alternates("ab", [English, sparse])); // nothing typed differs: the reading is the search
    }

    [Fact]
    public void Alternates_CappedWithoutRepeats()
    {
        var layouts = new List<WrongLayout.IKeyboardLayout> { English };
        for (int i = 0; i < 12; i++)
        {
            // Each layout types the first key (US English's q) as another letter; two of them alike (a repeat).
            layouts.Add(new FakeLayout(((char)('b' + (i % 11))).ToString()));
        }

        var readings = WrongLayout.Alternates("q", layouts);
        Assert.Equal(WrongLayout.MaxAlternates, readings.Count);
        Assert.Equal(readings.Count, readings.Distinct().Count());
    }

    [Fact]
    public void Matcher_RanksAReadingLast()
    {
        var matcher = FuzzyMatcher.Create("akuo", wholeWord: false, WrongLayout.Alternates("akuo", [English, Hebrew]))!;
        Assert.Equal(
            FuzzyExpect.Alternate(FuzzyExpect.Text("שלום", "BC-TEST שלום עולם", FuzzyMatcher.WholeWordQuality)),
            matcher.Quality("BC-TEST שלום עולם"));
        Assert.Equal(FuzzyExpect.Text("akuo", "BC-TEST akuo שלום", FuzzyMatcher.WholeWordQuality), matcher.Quality("BC-TEST akuo שלום"));
        Assert.Equal(0, matcher.Quality("BC-TEST nothing"));
    }

    /// <summary>The keys of EnglishKeys type these characters, in the same order.</summary>
    private sealed class FakeLayout(string typed) : WrongLayout.IKeyboardLayout
    {
        public LayoutKey? KeyOf(char c)
        {
            if (c is ' ' or (>= '0' and <= '9') or '-')
            {
                return new LayoutKey(c, 0);
            }

            int lower = typed.IndexOf(char.ToLowerInvariant(c));
            return lower < 0 ? null : new LayoutKey(EnglishKeys[lower], char.IsUpper(c) ? 1 : 0);
        }

        public string? TextOf(LayoutKey key)
        {
            if (key.VirtualKey is ' ' or (>= '0' and <= '9') or '-')
            {
                return ((char)key.VirtualKey).ToString();
            }

            int index = EnglishKeys.IndexOf((char)key.VirtualKey);
            if (index < 0 || index >= typed.Length)
            {
                return null;
            }

            char c = typed[index];
            return (key.Shift & 1) != 0 ? char.ToUpperInvariant(c).ToString() : c.ToString();
        }
    }
}
