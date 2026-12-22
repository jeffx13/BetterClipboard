using System.Globalization;
using System.Text.RegularExpressions;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Tests;

[Collection(InterfaceLanguage.Name)]
public sealed partial class LocalizationTests : IDisposable
{
    private const char StartRightToLeft = '\u202B';
    private const char End = '\u202C';
    private const char LeftToRightMark = '\u200E';

    public void Dispose() => UiText.Language = UiText.EnglishTag;

    [Theory]
    [InlineData("en", "zh-CN", "en")]
    [InlineData("ZH-HANS", "en-US", "zh-Hans")]
    [InlineData("system", "zh-SG", "zh-Hans")]
    [InlineData("system", "zh-TW", "en")]
    [InlineData("system", "es-MX", "es")]
    [InlineData("system", "ru-UA", "ru")]
    [InlineData("system", "he-IL", "he")]
    [InlineData("system", "fr-FR", "en")]
    [InlineData("fr", "zh-CN", "zh-Hans")]
    [InlineData(null, "", "en")]
    public void Resolve_TakesTheChoice_ThenWindows_ThenEnglish(string? selection, string windows, string expected) =>
        Assert.Equal(expected, UiText.Resolve(selection, CultureInfo.GetCultureInfo(windows)).Tag);

    [Fact]
    public void EveryTranslation_CanBeFilledIn()
    {
        foreach (var language in UiText.Languages)
        {
            foreach (var (key, text) in language.Strings)
            {
                object[] values = [.. Enumerable.Repeat<object>(1, Values().Matches(key).Count)];
                Assert.True(string.Format(CultureInfo.InvariantCulture, text, values).Length > 0, $"{language}: {key}");
            }

            foreach (string pattern in new[] { "d MMM", "d MMM yyyy" })
            {
                Assert.NotEmpty(DateTime.UnixEpoch.ToString(UiText.Translate(pattern, language), language.Culture));
            }
        }
    }

    [Fact]
    public void Format_PutsValuesInAsTheyAre()
    {
        UiText.Language = "zh-Hans";
        string error = "Settings {0} 中文 <>&";

        Assert.Equal("设置", UiText.Translate("Settings"));
        Assert.Equal("无法打开：" + error, UiText.Format($"Could not open it: {error}"));
        Assert.Equal("no catalog holds this", UiText.Translate("no catalog holds this"));
    }

    [Theory]
    [InlineData("en", 1, "one")]
    [InlineData("en", 0, "other")]
    [InlineData("en", 21, "other")]
    [InlineData("es", 1, "one")]
    [InlineData("zh-Hans", 1, "other")]
    [InlineData("ru", 1, "one")]
    [InlineData("ru", 21, "one")]
    [InlineData("ru", 11, "other")]
    [InlineData("ru", 111, "other")]
    [InlineData("ru", 3, "few")]
    [InlineData("ru", 34, "few")]
    [InlineData("ru", 13, "other")]
    [InlineData("ru", 5, "other")]
    [InlineData("ru", 100, "other")]
    public void PluralForm_FollowsTheLanguage(string language, long count, string expected) =>
        Assert.Equal(expected, UiText.PluralForm(language, count));

    [Theory]
    [InlineData("en", "1 file", "1,234 files")]
    [InlineData("zh-Hans", "1 个文件", "1,234 个文件")]
    public void Plural_WritesTheCount(string language, string one, string many)
    {
        UiText.Language = language;

        Assert.Equal(one, Files(1));
        Assert.Equal(many, Files(1234));
        Assert.Equal("2 widgets", UiText.Plural(2, $"{2} widget", $"{2} widgets"));

        static string Files(long count) => UiText.Plural(CultureInfo.InvariantCulture, count, $"{count:N0} file", $"{count:N0} files");
    }

    [Fact]
    public void Dates_AreInTheInterfaceLanguage()
    {
        var now = new DateTimeOffset(2026, 11, 8, 12, 0, 0, TimeSpan.Zero);
        UiText.Language = "zh-Hans";
        Assert.StartsWith("昨天 ", Ago(1), StringComparison.Ordinal);
        Assert.StartsWith("周四 ", Ago(3), StringComparison.Ordinal);
        Assert.Equal("9月29日", Ago(40));
        Assert.Equal("2025年10月4日", Ago(400));

        UiText.Language = "en";
        Assert.StartsWith("Thu ", Ago(3, "zh-CN"), StringComparison.Ordinal);
        Assert.Equal("Thu 12:00", Ago(3, "en-GB"));

        string Ago(int days, string regional = "en-US") =>
            RelativeTimeFormatter.Format(now.AddDays(-days), now, TimeZoneInfo.Utc, CultureInfo.GetCultureInfo(regional));
    }

    [Theory]
    [InlineData("ru", "812 байт", "120.6 КБ")]
    [InlineData("zh-Hans", "812 字节", "120.6 KB")]
    [InlineData("es", "812 bytes", "120.6 KB")]
    public void Sizes_AreInTheInterfaceLanguage(string language, string bytes, string kilobytes)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        UiText.Language = language;
        Assert.Equal([bytes, kilobytes], new[] { ByteSizeText.Format(812), ByteSizeText.Format(123_456) });
    }

    [Fact]
    public void Hebrew_ReadsFromTheRight()
    {
        UiText.Language = "he";
        string error = "Work";
        AssertEmbedded(UiText.Translate("Settings"));
        AssertEmbedded(UiText.Format($"Could not open it: {error}"));
        AssertEmbedded(UiText.JoinLine(" · ", ["Notepad", "לפני 5 דקות"]));

        // What joins or is joined stays as it is.
        Assert.Equal("d MMM", UiText.Translate("d MMM"));
        Assert.Equal(string.Empty, UiText.JoinLine(" · ", []));
        UiText.Language = "ru";
        Assert.Equal("Notepad · 5", UiText.JoinLine(" · ", ["Notepad", "5"]));

        static void AssertEmbedded(string text)
        {
            Assert.Equal((StartRightToLeft, End), (text[0], text[^1]));
            Assert.DoesNotContain(StartRightToLeft, text[1..]);
        }
    }

    [Theory]
    [InlineData("Notepad++", "Notepad++|")]
    [InlineData("Notepad++ · new 1", "Notepad++| · new 1")]
    [InlineData("Notepad++|", "Notepad++|")]
    [InlineData("C# and F#", "C#| and F#|")]
    [InlineData("Ctrl+Shift+P", "Ctrl+Shift+P")]
    [InlineData("C++17", "C++17")]
    [InlineData("60+ matching", "60+ matching")]
    [InlineData("+1", "+1")]
    [InlineData("", "")]
    public void SignsAtTheEndOfAWord_StayThere(string text, string expected) =>
        Assert.Equal(expected.Replace('|', LeftToRightMark), RightToLeftText.KeepTrailingSignsWithTheirWord(text.Replace('|', LeftToRightMark)));

    [GeneratedRegex(@"(?<!\{)\{\d")]
    private static partial Regex Values();
}
