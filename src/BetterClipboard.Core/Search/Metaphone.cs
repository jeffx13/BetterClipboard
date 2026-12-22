namespace BetterClipboard.Core.Search;

/// <summary>Lawrence Philips' Metaphone: words said alike get the same key, "smyth" and "smith".</summary>
internal static class Metaphone
{
    private const int MaxKeyLength = 16;

    public static string Encode(ReadOnlySpan<char> word)
    {
        Span<char> key = stackalloc char[MaxKeyLength];
        int length = Encode(word, key, ReadOnlySpan<char>.Empty);
        return new string(key[..Math.Max(0, length)]);
    }

    /// <summary>Stops at the first sound that differs.</summary>
    public static bool Matches(ReadOnlySpan<char> word, string target)
    {
        Span<char> key = stackalloc char[MaxKeyLength];
        return Encode(word, key, target) == target.Length;
    }

    /// <returns>-1 when it left <c>target</c>.</returns>
    private static int Encode(ReadOnlySpan<char> word, Span<char> key, ReadOnlySpan<char> target)
    {
        int n = word.Length;
        int length = 0;

        // The initial exceptions: KN, GN, PN, AE and WR drop their first letter; an initial X sounds like S; WH like W.
        int start = 0;
        if (n >= 2)
        {
            var first = word[..2];
            if (first is "kn" or "gn" or "pn" or "ae" or "wr")
            {
                start = 1;
            }
        }

        for (int i = start; i < n && length < MaxKeyLength; i++)
        {
            char c = word[i];
            if (c is < 'a' or > 'z')
            {
                break;
            }

            // A repeated letter is read once (C is the exception: "cc" in "accent" is two sounds).
            if (i > start && c == word[i - 1] && c != 'c')
            {
                continue;
            }

            char prev = i > 0 ? word[i - 1] : '\0';
            char next = i + 1 < n ? word[i + 1] : '\0';
            char after = i + 2 < n ? word[i + 2] : '\0';
            bool atStart = i == start;

            switch (c)
            {
                case 'a' or 'e' or 'i' or 'o' or 'u':
                    // Vowels only count as the word's first sound.
                    if (atStart && !Emit(key, ref length, char.ToUpperInvariant(c), target))
                    {
                        return -1;
                    }

                    break;

                case 'b':
                    // Silent in a final "mb" ("lamb", "dumb").
                    if (!(prev == 'm' && i == n - 1) && !Emit(key, ref length, 'B', target))
                    {
                        return -1;
                    }

                    break;

                case 'c':
                    if (prev == 's' && next is 'i' or 'e' or 'y')
                    {
                        break; // "sci", "sce", "scy": the C is silent
                    }

                    char cSound = next == 'i' && after == 'a' ? 'X' // "cia"
                        : next == 'h' ? (prev == 's' ? 'K' : 'X') // "sch" is hard, "ch" soft
                        : next is 'i' or 'e' or 'y' ? 'S'
                        : 'K';
                    if (!Emit(key, ref length, cSound, target))
                    {
                        return -1;
                    }

                    break;

                case 'd':
                    if (next == 'g' && after is 'e' or 'y' or 'i')
                    {
                        // "dge", "dgy", "dgi": one J, and the G and its vowel are read with it.
                        if (!Emit(key, ref length, 'J', target))
                        {
                            return -1;
                        }

                        i += 2;
                    }
                    else if (!Emit(key, ref length, 'T', target))
                    {
                        return -1;
                    }

                    break;

                case 'g':
                    if (next == 'h' && !(i + 2 >= n || IsVowel(after)))
                    {
                        break; // "gh" not at the end and not before a vowel: silent ("night")
                    }

                    if ((next == 'n' && i + 2 == n) || (next == 'n' && after == 'e' && i + 3 < n && word[i + 3] == 'd' && i + 4 == n))
                    {
                        break; // a final "gn" or "gned": silent ("sign", "signed")
                    }

                    if (!Emit(key, ref length, next is 'i' or 'e' or 'y' ? 'J' : 'K', target))
                    {
                        return -1;
                    }

                    break;

                case 'h':
                    // After these letters the h belongs to their sound; after a vowel and not before one it is silent.
                    if (prev is 'c' or 's' or 'p' or 't' or 'g')
                    {
                        break;
                    }

                    if (IsVowel(prev) && !IsVowel(next))
                    {
                        break;
                    }

                    if (!Emit(key, ref length, 'H', target))
                    {
                        return -1;
                    }

                    break;

                case 'k':
                    if (prev != 'c' && !Emit(key, ref length, 'K', target))
                    {
                        return -1; // "ck" is one K, emitted by the C
                    }

                    break;

                case 'p':
                    if (!Emit(key, ref length, next == 'h' ? 'F' : 'P', target))
                    {
                        return -1;
                    }

                    break;

                case 'q':
                    if (!Emit(key, ref length, 'K', target))
                    {
                        return -1;
                    }

                    break;

                case 's':
                    char sSound = next == 'h' || (next == 'i' && after is 'o' or 'a') ? 'X' : 'S';
                    if (!Emit(key, ref length, sSound, target))
                    {
                        return -1;
                    }

                    break;

                case 't':
                    if (next == 'c' && after == 'h')
                    {
                        break; // "tch": the T is silent, the CH speaks
                    }

                    char tSound = next == 'i' && after is 'a' or 'o' ? 'X' : next == 'h' ? '0' : 'T';
                    if (!Emit(key, ref length, tSound, target))
                    {
                        return -1;
                    }

                    break;

                case 'v':
                    if (!Emit(key, ref length, 'F', target))
                    {
                        return -1;
                    }

                    break;

                case 'w':
                    if (atStart && next == 'h')
                    {
                        // An initial "wh" sounds like W ("white"); the H is skipped.
                        if (!Emit(key, ref length, 'W', target))
                        {
                            return -1;
                        }

                        i++;
                    }
                    else if (IsVowel(next) && !Emit(key, ref length, 'W', target))
                    {
                        return -1;
                    }

                    break;

                case 'x':
                    if (atStart)
                    {
                        if (!Emit(key, ref length, 'S', target))
                        {
                            return -1;
                        }
                    }
                    else if (!Emit(key, ref length, 'K', target) || !Emit(key, ref length, 'S', target))
                    {
                        return -1;
                    }

                    break;

                case 'y':
                    if (IsVowel(next) && !Emit(key, ref length, 'Y', target))
                    {
                        return -1;
                    }

                    break;

                case 'z':
                    if (!Emit(key, ref length, 'S', target))
                    {
                        return -1;
                    }

                    break;

                default:
                    // F, J, L, M, N, R sound as written.
                    if (!Emit(key, ref length, char.ToUpperInvariant(c), target))
                    {
                        return -1;
                    }

                    break;
            }
        }

        return target.IsEmpty || length == target.Length ? length : -1;
    }

    private static bool Emit(Span<char> key, ref int length, char sound, ReadOnlySpan<char> target)
    {
        if (length >= MaxKeyLength)
        {
            return target.IsEmpty;
        }

        if (!target.IsEmpty && (length >= target.Length || target[length] != sound))
        {
            return false;
        }

        key[length++] = sound;
        return true;
    }

    private static bool IsVowel(char c) => c is 'a' or 'e' or 'i' or 'o' or 'u';
}
