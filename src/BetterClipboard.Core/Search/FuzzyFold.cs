using System.Buffers;
using System.Globalization;
using System.Text;

namespace BetterClipboard.Core.Search;

/// <summary>
/// What a character looks like typed on a plain keyboard, so that "cafe" finds "café". The search and the texts go through the same
/// table.
/// </summary>
internal static class FuzzyFold
{
    /// <summary>Filled as characters come up: one look per character instead of taking it apart.</summary>
    private static readonly string?[] Bmp = new string?[0x10000];

    private static readonly Dictionary<char, string> Special = new()
    {
        // Latin letters without a decomposition (the choices of most "ASCII folding" tables, e.g. Lucene's).
        ['ß'] = "ss", ['ẞ'] = "ss", ['æ'] = "ae", ['Æ'] = "ae", ['œ'] = "oe", ['Œ'] = "oe",
        ['ø'] = "o", ['Ø'] = "o", ['ł'] = "l", ['Ł'] = "l", ['đ'] = "d", ['Đ'] = "d", ['ð'] = "d", ['Ð'] = "d",
        ['þ'] = "th", ['Þ'] = "th", ['ħ'] = "h", ['Ħ'] = "h", ['ı'] = "i", ['ŧ'] = "t", ['Ŧ'] = "t", ['ĸ'] = "k",
        ['ŋ'] = "n", ['Ŋ'] = "n", ['ƒ'] = "f", ['ŀ'] = "l", ['Ŀ'] = "l",

        // As codes, because right-to-left letters show out of order: final sigma, the final letters of Hebrew, and Arabic's
        // variants and stretching stroke.
        ['\u03C2'] = "\u03C3",
        ['\u05DA'] = "\u05DB", ['\u05DD'] = "\u05DE", ['\u05DF'] = "\u05E0", ['\u05E3'] = "\u05E4", ['\u05E5'] = "\u05E6",
        ['\u0649'] = "\u064A", ['\u0629'] = "\u0647", ['\u0671'] = "\u0627", ['\u0640'] = string.Empty,

        // Quotes and primes that look like ' or ", as codes because they cannot be told apart.
        ['\u2018'] = "'", ['\u2019'] = "'", ['\u201A'] = "'", ['\u201B'] = "'", ['\u2032'] = "'", ['\u02BC'] = "'",

        // Double: left, right, low-9 and reversed-9 quotes, double prime, both guillemets.
        ['\u201C'] = "\"", ['\u201D'] = "\"", ['\u201E'] = "\"", ['\u201F'] = "\"", ['\u2033'] = "\"",
        ['\u00AB'] = "\"", ['\u00BB'] = "\"",

        // Dashes, minus signs and hyphens that look like "-".
        ['\u2010'] = "-", ['\u2011'] = "-", ['\u2012'] = "-", ['\u2013'] = "-", ['\u2014'] = "-", ['\u2015'] = "-",
        ['\u2043'] = "-", ['\u2212'] = "-", ['\uFE58'] = "-", ['\uFE63'] = "-", ['\uFF0D'] = "-",

        // As they are, the compiler would take them for line breaks.
        ['\u2028'] = " ", ['\u2029'] = " ",
    };

    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var builder = new StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c < 0x80)
            {
                builder.Append(FoldAscii(c));
            }
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
            {
                builder.Append(FoldSupplementary(text.Substring(i, 2)));
                i++;
            }
            else
            {
                builder.Append(FoldChar(c));
            }
        }

        return builder.ToString();
    }

    public static char FoldAscii(char c) => c switch
    {
        >= 'A' and <= 'Z' => (char)(c | 0x20),
        '\\' => '/',
        _ => c,
    };

    public static string FoldChar(char c)
    {
        var cached = Bmp[c];
        if (cached is not null)
        {
            return cached;
        }

        var folded = Compute(c);
        Bmp[c] = folded;
        return folded;
    }

    public static string FoldSupplementary(string pair)
    {
        if (Rune.DecodeFromUtf16(pair, out var rune, out _) != OperationStatus.Done)
        {
            return pair;
        }

        if (IsDropped(Rune.GetUnicodeCategory(rune)))
        {
            return string.Empty;
        }

        return Lowered(pair.Normalize(NormalizationForm.FormKD));
    }

    private static string Compute(char c)
    {
        if (c < 0x80)
        {
            return FoldAscii(c).ToString();
        }

        if (Special.TryGetValue(c, out var special))
        {
            return special;
        }

        if (char.IsSurrogate(c))
        {
            return c.ToString(); // a lone half: nothing to decompose (a pair goes through FoldSupplementary)
        }

        var category = char.GetUnicodeCategory(c);
        if (IsDropped(category))
        {
            return string.Empty;
        }

        if (category is UnicodeCategory.SpaceSeparator)
        {
            return " ";
        }

        string decomposed;
        try
        {
            decomposed = c.ToString().Normalize(NormalizationForm.FormKD);
        }
        catch (ArgumentException)
        {
            // Not a character Unicode assigns (a noncharacter): compared as it is.
            return char.ToLowerInvariant(c).ToString();
        }

        return Lowered(decomposed);
    }

    private static string Lowered(string decomposed)
    {
        var builder = new StringBuilder(decomposed.Length);
        foreach (var rune in decomposed.EnumerateRunes())
        {
            if (IsDropped(Rune.GetUnicodeCategory(rune)))
            {
                continue;
            }

            var lower = Rune.ToLowerInvariant(rune);
            if (lower.IsBmp)
            {
                char ch = (char)lower.Value;
                if (ch < 0x80)
                {
                    builder.Append(FoldAscii(ch));
                }
                else if (Special.TryGetValue(ch, out var special))
                {
                    builder.Append(special);
                }
                else
                {
                    builder.Append(ch);
                }
            }
            else
            {
                builder.Append(lower.ToString());
            }
        }

        return builder.ToString();
    }

    private static bool IsDropped(UnicodeCategory category) => category is UnicodeCategory.Format
        or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark;
}

/// <summary>
/// A folded text with the places where words and camel humps start. Its buffers are rented, so that a scan of thousands of items
/// allocates almost nothing.
/// </summary>
internal sealed class FuzzyText : IDisposable
{
    private const byte WordStart = 1;

    private const byte HumpStart = 2;

    private enum Kind : byte
    {
        Other,

        Lower,

        Upper,

        Caseless,

        Digit,
    }

    private char[] chars;

    private byte[] flags;

    private List<int>? anchors;

    private FuzzyText(int capacity)
    {
        chars = ArrayPool<char>.Shared.Rent(Math.Max(16, capacity));
        flags = ArrayPool<byte>.Shared.Rent(chars.Length);
    }

    public int Length { get; private set; }

    public ReadOnlySpan<char> Chars => chars.AsSpan(0, Length);

    public ulong Mask { get; private set; }

    /// <summary>A shared bit can only say "maybe there", never "not there" about a character that is.</summary>
    public static ulong CharBit(char c) => c switch
    {
        >= 'a' and <= 'z' => 1UL << (c - 'a'),
        >= '0' and <= '9' => 1UL << (26 + c - '0'),
        _ => 1UL << (36 + (c % 28)),
    };

    public char this[int index] => chars[index];

    /// <summary>Computed on first use: words found as typed do not need them.</summary>
    public IReadOnlyList<int> Anchors
    {
        get
        {
            if (anchors is null)
            {
                anchors = [];
                for (int i = 0; i < Length; i++)
                {
                    if ((flags[i] & HumpStart) != 0)
                    {
                        anchors.Add(i);
                    }
                }
            }

            return anchors;
        }
    }

    public bool IsHumpStart(int index) => (flags[index] & HumpStart) != 0;

    public static bool IsWordChar(char c) => char.IsLetterOrDigit(c);

    public static FuzzyText Fold(string text)
    {
        var result = new FuzzyText(text.Length + 8);
        var previous = Kind.Other;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            string? folded = null;
            char single = '\0';
            int width = 1;
            Kind kind;
            if (c < 0x80)
            {
                single = FuzzyFold.FoldAscii(c);
                kind = c switch
                {
                    >= 'a' and <= 'z' => Kind.Lower,
                    >= 'A' and <= 'Z' => Kind.Upper,
                    >= '0' and <= '9' => Kind.Digit,
                    _ => Kind.Other,
                };
            }
            else
            {
                UnicodeCategory category;
                if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    var pair = text.Substring(i, 2);
                    folded = FuzzyFold.FoldSupplementary(pair);
                    category = CharUnicodeInfo.GetUnicodeCategory(pair, 0);
                    width = 2;
                }
                else
                {
                    folded = FuzzyFold.FoldChar(c);
                    category = char.GetUnicodeCategory(c);
                }

                if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                    or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
                {
                    // Belongs to the letter before it, so the next character's boundary is not measured from it.
                    result.Append(folded, 0);
                    i += width - 1;
                    continue;
                }

                kind = category switch
                {
                    UnicodeCategory.LowercaseLetter => Kind.Lower,
                    UnicodeCategory.UppercaseLetter or UnicodeCategory.TitlecaseLetter => Kind.Upper,
                    UnicodeCategory.OtherLetter or UnicodeCategory.ModifierLetter => Kind.Caseless,
                    UnicodeCategory.DecimalDigitNumber => Kind.Digit,
                    _ => Kind.Other,
                };
            }

            byte flag = 0;
            if (kind != Kind.Other)
            {
                if (previous == Kind.Other)
                {
                    flag = WordStart | HumpStart;
                }
                else if ((previous == Kind.Lower && kind == Kind.Upper)
                    || (previous == Kind.Upper && kind == Kind.Upper && NextIsLower(text, i + width))
                    || (previous == Kind.Digit) != (kind == Kind.Digit))
                {
                    flag = HumpStart;
                }
            }

            if (folded is null)
            {
                result.Append(single, flag);
            }
            else
            {
                result.Append(folded, flag);
            }

            previous = kind;
            i += width - 1;
        }

        return result;
    }

    public void Dispose()
    {
        if (chars.Length > 0)
        {
            ArrayPool<char>.Shared.Return(chars);
            ArrayPool<byte>.Shared.Return(flags);
            chars = [];
            flags = [];
            Length = 0;
        }
    }

    private static bool NextIsLower(string text, int index)
    {
        for (int i = index; i < text.Length; i++)
        {
            var category = char.GetUnicodeCategory(text[i]);
            if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
                or UnicodeCategory.EnclosingMark or UnicodeCategory.Format)
            {
                continue;
            }

            return category == UnicodeCategory.LowercaseLetter;
        }

        return false;
    }

    private void Append(char c, byte flag)
    {
        EnsureRoom(1);
        chars[Length] = c;
        flags[Length] = flag;
        Mask |= CharBit(c);
        Length++;
    }

    private void Append(string folded, byte flag)
    {
        if (folded.Length == 0)
        {
            return;
        }

        EnsureRoom(folded.Length);
        folded.CopyTo(0, chars, Length, folded.Length);
        flags[Length] = flag;
        Mask |= CharBit(folded[0]);
        for (int k = 1; k < folded.Length; k++)
        {
            flags[Length + k] = 0;
            Mask |= CharBit(folded[k]);
        }

        Length += folded.Length;
    }

    private void EnsureRoom(int extra)
    {
        if (Length + extra <= chars.Length)
        {
            return;
        }

        int size = Math.Max(chars.Length * 2, Length + extra);
        var newChars = ArrayPool<char>.Shared.Rent(size);
        var newFlags = ArrayPool<byte>.Shared.Rent(newChars.Length);
        Array.Copy(chars, newChars, Length);
        Array.Copy(flags, newFlags, Length);
        ArrayPool<char>.Shared.Return(chars);
        ArrayPool<byte>.Shared.Return(flags);
        chars = newChars;
        flags = newFlags;
    }
}
