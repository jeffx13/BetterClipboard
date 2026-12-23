using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class TextFinderTests
{
    [Theory]
    [InlineData("red fox", SearchOptions.None, "a RED\n fox, one red hat", "RED\n fox")]
    [InlineData("red fox", SearchOptions.None, "a fox in red", "fox|red")]
    [InlineData("red fox", SearchOptions.WholeWord, "red foxes, a red coat, a fox", "red|red|fox")]
    [InlineData("a.c d", SearchOptions.None, "abc d, a.c d", "a.c d")]
    [InlineData("r.d f", SearchOptions.Regex, "red fox, r.d fox", "red f|r.d f")]
    public void FindIn_PrefersTheWordsAsTheyWereTyped(string typed, SearchOptions options, string text, string expected)
    {
        var hits = TextFinder.Create(typed, options)!.FindIn(text);
        Assert.Equal(expected, string.Join('|', hits.Select(hit => text.Substring(hit.Start, hit.Length))));
    }

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(2, 4, 0, 0)]
    [InlineData(2, 4, 1, 1)]
    [InlineData(5, 5, 1, 1)]
    [InlineData(20, 22, 1, 0)]
    [InlineData(20, 22, -1, 1)]
    [InlineData(2, 4, -1, 2)]
    [InlineData(30, 30, 0, 0)]
    public void Step_GoesRoundFromTheSelection(int start, int end, int direction, int expected) =>
        Assert.Equal(expected, TextFinder.Step([new(2, 2), new(10, 2), new(20, 2)], start, end, direction));

    [Fact]
    public void NothingToFind()
    {
        Assert.Null(TextFinder.Create("  ", SearchOptions.None));
        Assert.Equal(-1, TextFinder.Step([], 0, 0, 1));
        Assert.Throws<SearchPatternException>(() => TextFinder.Create("(", SearchOptions.Regex));
    }
}
