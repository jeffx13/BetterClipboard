using System.Globalization;
using BetterClipboard.Core.Content;

namespace BetterClipboard.Core.Tests;

public sealed class TextTransformsTests
{
    [Theory]
    [InlineData(TextTransform.Trim, "\r\n\r\nline 1\r\n  line 2\r\n", "line 1\r\n  line 2")]
    [InlineData(TextTransform.Trim, "  x \n", "  x")]
    [InlineData(TextTransform.UpperCase, "héllo wörld 中文\r\na", "HÉLLO WÖRLD 中文\r\nA")]
    [InlineData(TextTransform.LowerCase, "HÉLLO WÖRLD 中文\r\nA", "héllo wörld 中文\r\na")]
    [InlineData(TextTransform.DecodeUrl, "a%20b+c", "a b+c")]
    [InlineData(TextTransform.DecodeUrl, "%E4%B8%AD%E6%96%87", "中文")]
    [InlineData(TextTransform.DecodeUrl, "https://x.test/?q=a%26b%3Dc\r\n%C3%A9", "https://x.test/?q=a&b=c\r\né")]
    [InlineData(TextTransform.DecodeUrl, "100%", "100%")]
    [InlineData(TextTransform.DecodeUrl, "%zz", "%zz")]
    [InlineData(TextTransform.JoinLines, "a\nb", "a b")]
    [InlineData(TextTransform.JoinLines, "a  \r\n   b", "a b")]
    [InlineData(TextTransform.JoinLines, "a\r\n\r\n\r\nb", "a b")]
    [InlineData(TextTransform.JoinLines, "a\rb\u2028c\u2029d\u0085e", "a b c d e")]
    [InlineData(TextTransform.JoinLines, "\r\n\r\na\nb\r\n", "a b")]
    [InlineData(TextTransform.JoinLines, "no  break  here", "no  break  here")]
    [InlineData(TextTransform.JoinLines, "\n\n", "")]
    [InlineData(TextTransform.JoinLines, "中文\n文本", "中文文本")]
    [InlineData(TextTransform.JoinLines, "你好\n\n\n世界", "你好世界")]
    [InlineData(TextTransform.JoinLines, "中文\ntext", "中文 text")]
    [InlineData(TextTransform.JoinLines, "hello\n世界", "hello 世界")]
    [InlineData(TextTransform.JoinLines, "こんにちは\n안녕", "こんにちは안녕")]
    [InlineData(TextTransform.JoinLines, "中文\n第二行\nthree", "中文第二行 three")]
    [InlineData(TextTransform.JoinLines, "\n你好\n世界\n", "你好世界")]
    [InlineData(TextTransform.JoinLines, "inter-\nnational", "inter- national")]
    public void TryApply_Transforms(TextTransform transform, string text, string expected)
    {
        Assert.True(TextTransforms.TryApply(transform, text, out var result));
        Assert.Equal(expected, result);
    }

    [Fact]
    public void Case_UsesTheInvariantCulture_AndTitleCaseTheCurrentOne()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            Assert.True(TextTransforms.TryApply(TextTransform.UpperCase, "title", out var upper));
            Assert.Equal("TITLE", upper);
            Assert.True(TextTransforms.TryApply(TextTransform.LowerCase, "TITLE", out var lower));
            Assert.Equal("title", lower);

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            Assert.True(TextTransforms.TryApply(TextTransform.TitleCase, "hello world", out var title));
            Assert.Equal("Hello World", title);
            Assert.True(TextTransforms.TryApply(TextTransform.TitleCase, "NASA launch\r\nline two 中文 text", out title));
            Assert.Equal("NASA Launch\r\nLine Two 中文 Text", title);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Fact]
    public void PrettyJson_IndentsAndKeepsUnicode()
    {
        Assert.True(TextTransforms.TryApply(TextTransform.PrettyJson, "{\"a\":1.0,\"b\":[1,2],\"c\":\"中文é\",\"d\":\"\\u4e2d\"}", out var result));
        Assert.Equal("{\n  \"a\": 1.0,\n  \"b\": [\n    1,\n    2\n  ],\n  \"c\": \"中文é\",\n  \"d\": \"中\"\n}", result);
        Assert.True(TextTransforms.TryApply(TextTransform.PrettyJson, "{\r\n\"a\":[1]}", out result));
        Assert.Equal("{\r\n  \"a\": [\r\n    1\r\n  ]\r\n}", result);
    }

    [Theory]
    [InlineData("{not json}")]
    [InlineData("{\"a\":1,}")]
    [InlineData("")]
    [InlineData("   ")]
    public void PrettyJson_RefusesInvalidJson(string text)
    {
        Assert.False(TextTransforms.TryApply(TextTransform.PrettyJson, text, out var result));
        Assert.Equal(text, result);
    }

    [Fact]
    public void TryApply_HandlesEmptyTextForEveryTransform()
    {
        foreach (var transform in Enum.GetValues<TextTransform>())
        {
            Assert.Equal(transform != TextTransform.PrettyJson, TextTransforms.TryApply(transform, string.Empty, out var result));
            Assert.Equal(string.Empty, result);
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => TextTransforms.TryApply((TextTransform)99, "x", out _));
    }

    [Theory]
    [InlineData("one two\nthree four", "one two three four")]
    [InlineData("one\n\n\n\ntwo", "one\n\ntwo")]
    [InlineData("first line\nsecond line\n\nnext paragraph\nends here", "first line second line\n\nnext paragraph ends here")]
    [InlineData("\n\n  lead\nand  tail  \n\n", "lead and tail")]
    [InlineData("a \t b\t\tc", "a b c")]
    [InlineData("a\n \t \nb", "a\n\nb")]
    [InlineData("  \n\t\n ", "")]
    [InlineData("a\r\nb\r\n\r\n\r\nc\r\nd\r\n", "a b\r\n\r\nc d")]
    [InlineData("a\rb\n\nc", "a b\n\nc")]
    [InlineData("这是第一行\n这是第二行", "这是第一行这是第二行")]
    [InlineData("你好，\n世界。", "你好，世界。")]
    [InlineData("これは\nテストです", "これはテストです")]
    [InlineData("안녕하세요\n세계", "안녕하세요세계")]
    [InlineData("中文\nEnglish", "中文 English")]
    [InlineData("English\n中文", "English 中文")]
    [InlineData("Hello 你好\n世界 world", "Hello 你好世界 world")]
    [InlineData("第一段第一行\n第一段第二行\n\n第二段\n仍是第二段", "第一段第一行第一段第二行\n\n第二段仍是第二段")]
    [InlineData("𠀀\n𠀁", "𠀀𠀁")]
    [InlineData("inter-\nnational", "inter-national")]
    [InlineData("well-\nknown fact", "well-known fact")]
    [InlineData("a - \nb", "a - b")]
    [InlineData("5-\n6", "5- 6")]
    [InlineData("end -\nstart", "end - start")]
    [InlineData("dash\u2010\nword", "dash\u2010word")]
    [InlineData("intro\n- one\n- two", "intro\n- one\n- two")]
    [InlineData("* a\n* b\n* c", "* a\n* b\n* c")]
    [InlineData("\u2022 a\n\u2022 b", "\u2022 a\n\u2022 b")]
    [InlineData("1. first\n2. second\n10. tenth", "1. first\n2. second\n10. tenth")]
    [InlineData("1) first\n2) second", "1) first\n2) second")]
    [InlineData("- item that wraps\nonto a second line\n- next", "- item that wraps onto a second line\n- next")]
    [InlineData("-not a list\nsecond", "-not a list second")]
    [InlineData("1.5 liters\nof milk", "1.5 liters of milk")]
    [InlineData("  -   spaced item\n  *   other", "- spaced item\n* other")]
    [InlineData("事项：\n- 第一项\n- 第二项", "事项：\n- 第一项\n- 第二项")]
    [InlineData("list:\n- a\n\nafter the list\nmore", "list:\n- a\n\nafter the list more")]
    public void Tidy_ReflowsParagraphs(string text, string expected)
    {
        Assert.Equal(expected, TextTransforms.Tidy(text));
        Assert.True(TextTransforms.TryApply(TextTransform.Tidy, text, out var applied));
        Assert.Equal(expected, applied);
        Assert.Equal(expected, TextTransforms.Tidy(expected));
    }

    [Theory]
    [InlineData("a b", "a\nb", true)]
    [InlineData("same", "same", false)]
    [InlineData("Same", "same", true)]
    [InlineData("x\r\n", "x\n", true)]
    [InlineData(null, "text read from a picture", true)]
    [InlineData("a", "", false)]
    [InlineData(null, "", false)]
    public void IsNewCard_NotForTheCardsOwnText(string? source, string result, bool expected) =>
        Assert.Equal(expected, TextTransforms.IsNewCard(source, result));
}
