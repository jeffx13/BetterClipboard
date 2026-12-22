using System.Globalization;
using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Tests;

public sealed class SearchTypingTests
{
    private static readonly string[] Pieces =
    [
        "a", "Z", "7", "_", "+", ".", "!", " ", "\u00A0", "\u05E9", "\u00E9", "e\u0301", "\U0001F600",
        "\U0001F468\u200D\U0001F469\u200D\U0001F467", "\U0001F1EE\U0001F1F1", "\u20AC", "\t", "\r", "\u001B",
    ];

    public static TheoryData<string?, string?, string> Appends => new()
    {
        { null, "a", "a" },
        { "", "a", "a" },
        { "ab", "c", "abc" },
        { "ab", null, "ab" },
        { "ab", "", "ab" },

        // Enter, Tab, Esc, Ctrl+C's character, Ctrl+Backspace's DEL, and a C1 control: none of them belongs in a search.
        { "ab", "\r", "ab" },
        { "ab", "\t", "ab" },
        { "ab", "\u001B", "ab" },
        { "ab", "\u0003", "ab" },
        { "ab", "\u007F", "ab" },
        { "ab", "\u0085", "ab" },
        { "a", "\t b", "a b" },

        // A dead key that did not combine types two characters; a character beyond the BMP comes as a surrogate pair.
        { "", "\u00B4x", "\u00B4x" },
        { "x", "\U0001F600", "x\U0001F600" },
        { "", "\u05E9", "\u05E9" },
        { "\u20AC", "@", "\u20AC@" },
    };

    public static TheoryData<string?, string> Erasures => new()
    {
        { null, "" },
        { "", "" },
        { "a", "" },
        { "ab", "a" },
        { "ab ", "ab" },

        // Each is one character to the person typing: a letter with its accent, an emoji, a family of joined emoji, a flag, a
        // Hebrew letter with its marks.
        { "ae\u0301", "a" },
        { "a\U0001F600", "a" },
        { "a\U0001F468\u200D\U0001F469\u200D\U0001F467", "a" },
        { "a\U0001F1EE\U0001F1F1", "a" },
        { "a\u05E9\u05B8\u05C1", "a" },

        // A lone surrogate (never typed, but possible in pasted text) goes alone.
        { "a\uD83D", "a" },
    };

    public static TheoryData<string?, string> WordErasures => new()
    {
        { null, "" },
        { "", "" },
        { "   ", "" },
        { "hello", "" },
        { "hello world", "hello " },
        { "hello world  ", "hello " },
        { "word\t", "" },
        { "a b\u00A0", "a " },
        { "x 123", "x " },
        { "a+b", "a+" },
        { "a++", "a" },
        { "abc!?", "abc" },
        { "foo_bar", "" },
        { "C:\\path\\to", "C:\\path\\" },
        { "cafe\u0301 latte", "cafe\u0301 " },
        { "latte cafe\u0301", "latte " },
        { "say \U0001F600\U0001F600", "say " },
        { "\u05E9\u05DC\u05D5\u05DD \u05E2\u05D5\u05DC\u05DD", "\u05E9\u05DC\u05D5\u05DD " },
    };

    [Theory]
    [MemberData(nameof(Appends))]
    public void Append_AddsPrintableCharactersAtTheEnd(string? current, string? typed, string expected) =>
        Assert.Equal(expected, SearchTyping.Append(current, typed));

    [Fact]
    public void Append_StopsAtTheLimit_WithoutHalfACharacter()
    {
        string full = new('a', SearchTyping.MaxLength);
        Assert.Equal(full, SearchTyping.Append(full, "b"));

        string almost = new('a', SearchTyping.MaxLength - 1);
        Assert.Equal(almost + "b", SearchTyping.Append(almost, "bc"));
        Assert.Equal(almost, SearchTyping.Append(almost, "\U0001F600"));

        Assert.Equal("a\uD83D", SearchTyping.Append("a\uD83D", "\t"));
    }

    [Theory]
    [MemberData(nameof(Erasures))]
    public void EraseLast_TakesOneWholeCharacter(string? current, string expected) =>
        Assert.Equal(expected, SearchTyping.EraseLast(current));

    [Theory]
    [MemberData(nameof(WordErasures))]
    public void EraseLastWord_TakesTheLastWord(string? current, string expected) =>
        Assert.Equal(expected, SearchTyping.EraseLastWord(current));

    [Fact]
    public void RandomEdits_KeepEveryRule()
    {
        var random = new Random(20261120);
        for (int run = 0; run < 2000; run++)
        {
            string text = string.Empty;
            int steps = random.Next(1, 41);
            for (int step = 0; step < steps; step++)
            {
                string before = text;
                switch (random.Next(4))
                {
                    case 0:
                    case 1:
                        text = SearchTyping.Append(text, Pieces[random.Next(Pieces.Length)]);
                        Assert.StartsWith(before, text, StringComparison.Ordinal);
                        break;
                    case 2:
                        text = SearchTyping.EraseLast(text);
                        Assert.StartsWith(text, before, StringComparison.Ordinal);
                        if (before.Length > 0)
                        {
                            Assert.Equal(new StringInfo(before).LengthInTextElements - 1, new StringInfo(text).LengthInTextElements);
                        }

                        break;
                    default:
                        text = SearchTyping.EraseLastWord(text);
                        Assert.StartsWith(text, before, StringComparison.Ordinal);
                        if (!string.IsNullOrWhiteSpace(before))
                        {
                            Assert.True(text.Length < before.Length, $"Ctrl+Backspace took nothing from {Escape(before)}.");
                        }

                        break;
                }

                Assert.True(text.Length <= SearchTyping.MaxLength);
                Assert.DoesNotContain(text, char.IsControl);
                Assert.True(IsWellFormed(text), $"A lone surrogate in {Escape(text)}.");
            }
        }
    }

    private static bool IsWellFormed(string text)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (char.IsHighSurrogate(text[i]))
            {
                if (i + 1 >= text.Length || !char.IsLowSurrogate(text[i + 1]))
                {
                    return false;
                }

                i++;
            }
            else if (char.IsLowSurrogate(text[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static string Escape(string text) =>
        string.Concat(text.Select(c => c is >= ' ' and <= '~' ? c.ToString() : $"\\u{(int)c:X4}"));
}
