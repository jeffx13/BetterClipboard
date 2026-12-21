using System.Numerics;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Search;

public static class PinyinMatcher
{
    public const int MaxScanChars = 8192;

    internal const char FirstHanChar = '\u2E80';

    public const int MaxWordLength = 63;

    public static bool IsPinyinWord(ReadOnlySpan<char> word)
    {
        if (word.IsEmpty || word.Length > MaxWordLength)
        {
            return false;
        }

        bool letter = false;
        foreach (char c in word)
        {
            if (char.IsAsciiLetter(c))
            {
                letter = true;
            }
            else if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        return letter;
    }

    public static bool Contains(string? text, string word, bool matchCase = false, bool wholeWord = false) =>
        Find(text, 0, word, matchCase, wholeWord).Length > 0;

    public static List<TextSpan> Spans(string? text, string word, bool matchCase = false, bool wholeWord = false)
    {
        var spans = new List<TextSpan>();
        int offset = 0;
        while (Find(text, offset, word, matchCase, wholeWord) is { Length: > 0 } span)
        {
            spans.Add(span);
            offset = span.Start + span.Length;
        }

        return spans;
    }

    internal static int FirstHan(string text, int from = 0)
    {
        int end = Math.Min(text.Length, MaxScanChars);
        for (int i = from; i < end; i++)
        {
            int next = text.AsSpan(i, end - i).IndexOfAnyExceptInRange('\0', (char)(FirstHanChar - 1));
            if (next < 0)
            {
                return -1;
            }

            i += next;
            if (PinyinTable.ReadingsOf(text[i]) is not null)
            {
                return i;
            }
        }

        return -1;
    }

    private static TextSpan Find(string? text, int offset, string word, bool matchCase, bool wholeWord)
    {
        if (string.IsNullOrEmpty(text) || !IsPinyinWord(word) || FirstHan(text, offset) is not (>= 0 and var first))
        {
            return default;
        }

        int end = Math.Min(text.Length, MaxScanChars);
        Span<char> typed = stackalloc char[word.Length];
        if (matchCase)
        {
            word.CopyTo(typed);
        }
        else
        {
            word.AsSpan().ToLowerInvariant(typed);
        }

        for (int start = Math.Max(offset, first - word.Length + 1); start < end; start++)
        {
            int length = RunFrom(text, start, end, typed, matchCase, wholeWord);
            if (length > 0)
            {
                return new TextSpan(start, length);
            }
        }

        return default;
    }

    private static int RunFrom(string text, int start, int end, ReadOnlySpan<char> typed, bool matchCase, bool wholeWord)
    {
        ulong plain = 1;
        ulong han = 0;
        ulong done = 1UL << typed.Length;
        for (int i = start; i < end && (plain | han) != 0; i++)
        {
            char c = text[i];
            var readings = PinyinTable.ReadingsOf(c);
            char folded = matchCase ? c : char.ToLowerInvariant(c);
            ulong nextPlain = 0;
            ulong nextHan = 0;
            for (ulong live = plain | han; live != 0; live &= live - 1)
            {
                int j = BitOperations.TrailingZeroCount(live);
                if (readings is null)
                {
                    if (j < typed.Length && typed[j] == folded)
                    {
                        nextPlain |= (plain >> j & 1) << (j + 1);
                        nextHan |= (han >> j & 1) << (j + 1);
                    }
                }
                else
                {
                    foreach (var reading in readings)
                    {
                        for (int k = 0; k < reading.Length && j + k < typed.Length && Spells(typed[j + k], reading[k]); k++)
                        {
                            nextHan |= 1UL << (j + k + 1);
                        }
                    }
                }
            }

            plain = nextPlain;
            han = nextHan;
            if ((han & done) != 0 && (!wholeWord || SearchMatcher.IsWholeWord(text, start, i - start + 1)))
            {
                return i - start + 1;
            }
        }

        return 0;
    }

    private static bool Spells(char typed, char reading) => typed == reading || (reading == 'v' && typed == 'u');
}
