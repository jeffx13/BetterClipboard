using BetterClipboard.Core.Content;

namespace BetterClipboard.Core.Tests;

public sealed class TextTrimTests
{
    [Theory]
    [InlineData("\n\n    foo()  \n\n", "    foo()")]
    [InlineData("  hello  ", "  hello")]
    [InlineData("\r\n\r\nline 1\r\n  line 2\r\n", "line 1\r\n  line 2")]
    [InlineData("a  \nb \t ", "a  \nb \t")]
    [InlineData("a\tb\t\t \n\u00A0\u3000\r\n", "a\tb\t\t")]
    [InlineData("\n\ncol1\t\t\n", "col1\t\t")]
    [InlineData(" \u00A0\n\tx", "\tx")]
    [InlineData("中文\u3000\u3000", "中文")]
    public void TrimEnds_RemovesBlankLinesAndTrailingSpace(string text, string expected) =>
        Assert.Equal(expected, TextTrim.TrimEnds(text));

    [Theory]
    [InlineData("x")]
    [InlineData("    indented")]
    [InlineData("")]
    [InlineData("   \n\t ")]
    public void TrimEnds_KeepsTextWithNothingToTrim(string text) => Assert.Same(text, TextTrim.TrimEnds(text));
}
