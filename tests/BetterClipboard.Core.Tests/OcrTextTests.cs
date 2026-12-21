using BetterClipboard.Core.Content;

namespace BetterClipboard.Core.Tests;

public sealed class OcrTextTests
{
    [Theory]
    [InlineData("你 好 世 界", "你好世界")]
    [InlineData("Hello 你 好 world", "Hello 你好 world")]
    [InlineData("中 文 ABC 123", "中文 ABC 123")]
    [InlineData("ABC  中", "ABC  中")]
    [InlineData("中 ， 文 。", "中，文。")]
    [InlineData("ひ ら が な カ ナ", "ひらがなカナ")]
    [InlineData("\U00020000 \U00020001", "\U00020000\U00020001")]
    [InlineData("한 국 어", "한 국 어")]
    [InlineData("two  latin words", "two  latin words")]
    [InlineData("  中  文  ", "中文")]
    public void RemoveSpacesBetweenCjk_KeepsLatinSpaces(string line, string expected) =>
        Assert.Equal(expected, OcrText.RemoveSpacesBetweenCjk(line));

    [Theory]
    [InlineData("He110 world", false)]
    [InlineData("한국어", false)]
    [InlineData("", false)]
    [InlineData("Hello 你好", true)]
    [InlineData("\U00020000", true)]
    public void ContainsCjk_FindsChineseAndJapaneseCharacters(string text, bool expected) =>
        Assert.Equal(expected, OcrText.ContainsCjk(text));
}
