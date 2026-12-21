using BetterClipboard.Core.Content;

namespace BetterClipboard.Core.Tests;

public sealed class OcrLineMergeTests
{
    private static OcrTextLine Line(string text, int row, double left = 0, double width = 300) =>
        new(text, left, row * 50, left + width, (row * 50) + 40);

    [Fact]
    public void ChineseOnly_KeepsTheChineseLines()
    {
        var chinese = new[] { Line("你 好 世 界", 0), Line("剪 贴 板", 1) };
        Assert.Equal("你好世界\n剪贴板", OcrLineMerge.Merge(chinese, []));
    }

    [Fact]
    public void EnglishOnly_KeepsTheOtherEnginesLines()
    {
        var english = new[] { Line("Hello World", 0), Line("Quick brown fox", 1) };
        Assert.Equal("Hello World\nQuick brown fox", OcrLineMerge.Merge([], english));
        Assert.Equal(string.Empty, OcrLineMerge.Merge([], []));
        Assert.Equal("a", OcrLineMerge.Merge([], [Line("", 0), Line("a", 1), Line("   ", 2)]));
    }

    [Fact]
    public void MixedLines_PickTheEngineThatReadsEachLineWell()
    {
        var chinese = new[] { Line("He110 Wor1d", 0), Line("你 好 Hello 世界", 1), Line("0123 abc", 2) };
        var other = new[] { Line("Hello World", 0), Line("Hello", 1, 120, 90), Line("0123 abc", 2) };

        Assert.Equal("Hello World\n你好 Hello 世界\n0123 abc", OcrLineMerge.Merge(chinese, other));
    }

    [Fact]
    public void UnpairedLines_AreKeptInReadingOrder()
    {
        var chinese = new[] { Line("你好", 1), Line("n0 cjk here", 3) };
        var other = new[] { Line("Title", 0), Line("Footer", 4), Line("Sidebar", 1, 400, 100) };

        Assert.Equal("Title\n你好\nSidebar\nn0 cjk here\nFooter", OcrLineMerge.Merge(chinese, other));
    }

    [Fact]
    public void Pairing_UsesVerticalOverlapAndUsesEachLineOnce()
    {
        var chinese = new[] { Line("He110", 0, 0, 100), Line("W0r1d", 0, 200, 100) };
        var other = new[] { Line("World", 0, 200, 100), Line("Hello", 0, 0, 100) };
        Assert.Equal("Hello\nWorld", OcrLineMerge.Merge(chinese, other));

        Assert.Equal("a1\na2", OcrLineMerge.Merge([Line("a1", 0)], [Line("a2", 1)]));
        Assert.Equal("up\ndown", OcrLineMerge.Merge([new OcrTextLine("up", 0, 0, 100, 40)], [new OcrTextLine("down", 0, 30, 100, 70)]));
    }
}
