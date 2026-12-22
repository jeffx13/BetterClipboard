using System.Globalization;

namespace BetterClipboard.Core.Search;

/// <summary>
/// How well a text matches a search that forgives mistakes, from 0 to 1. Every word must be found; the worst found one counts, less
/// a little for longer words and texts, so that exact and short matches come first.
/// </summary>
internal sealed class FuzzyMatcher
{
    public const double WholeWordQuality = 1.0;

    public const double WordStartQuality = 0.99;

    public const double InsideQuality = 0.98;

    public const double JoinedQuality = 0.85;

    public const double OneTypoQuality = 0.85;

    public const double TwoTyposQuality = 0.80;

    public const double HumpsQuality = 0.80;

    public const double InOrderQuality = 0.78;

    public const double SoundsAlikeQuality = 0.50;

    public const double PinyinQuality = 0.30;

    public const double AlternateBase = 0.40;

    public const double AlternateSpan = 0.20;

    /// <summary>How much longer the matched word is counts less than any step between two kinds of match.</summary>
    public const double WordLengthRoom = 0.04;

    /// <summary>The same for the length of the text.</summary>
    public const double TextLengthRoom = 0.035;

    private const int OneTypoLength = 5;

    private const int TwoTyposLength = 8;

    private const int MaxCloseWordLength = 64;

    /// <summary>Two letters in order would match nearly anything.</summary>
    private const int MinAbbreviationLength = 3;

    private const int MinSoundLength = 4;

    private const int MinSoundKeyLength = 3;

    public const int MaxAlternates = 8;

    private const int MaxSeparatorRun = 3;

    private const int HumpBudget = 512;

    private readonly Word[] words;

    private readonly Word[][] alternates;

    private readonly bool wholeWord;

    private readonly bool pinyin;

    private FuzzyMatcher(Word[] words, Word[][] alternates, bool wholeWord, bool pinyin)
    {
        this.words = words;
        this.alternates = alternates;
        this.wholeWord = wholeWord;
        this.pinyin = pinyin;
    }

    public IReadOnlyList<string> Words => [.. words.Select(w => w.Text)];

    /// <returns>Null when there is nothing to look for.</returns>
    public static FuzzyMatcher? Create(string? search, bool wholeWord, IReadOnlyList<string>? alternates, bool pinyin = false)
    {
        var main = Compile(search, sounds: true);
        if (main.Length == 0)
        {
            return null;
        }

        var seen = new HashSet<string>(StringComparer.Ordinal) { Signature(main) };
        var compiled = new List<Word[]>();
        foreach (var alternate in alternates ?? [])
        {
            var words = Compile(alternate, sounds: false);
            if (words.Length > 0 && seen.Add(Signature(words)))
            {
                compiled.Add(words);
                if (compiled.Count == MaxAlternates)
                {
                    break;
                }
            }
        }

        return new FuzzyMatcher(main, [.. compiled], wholeWord, pinyin);
    }

    public double Quality(string? text, bool withPinyin = true)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        using var folded = FuzzyText.Fold(text);
        if (folded.Length == 0)
        {
            return 0;
        }

        // White space at the ends does not show, so it does not count.
        int textLength = TrimmedLength(folded);
        string? han = withPinyin && pinyin && PinyinMatcher.FirstHan(text) >= 0 ? text : null;
        double best = QueryQuality(words, folded, textLength, sounds: true, han);

        // A search read in another layout never beats what the search as typed found.
        if (best >= AlternateBase + AlternateSpan)
        {
            return best;
        }

        foreach (var alternate in alternates)
        {
            double quality = QueryQuality(alternate, folded, textLength, sounds: false);
            if (quality > 0)
            {
                best = Math.Max(best, AlternateBase + (AlternateSpan * quality));
            }
        }

        return best;
    }

    internal static double Closeness(int search, int found) =>
        search <= 0 || found <= 0 ? 0 : (double)Math.Min(search, found) / Math.Max(search, found);

    internal static double WordQuality(double level, double closeness) => level - (WordLengthRoom * (1 - closeness));

    internal static double TextQuality(double weakest, double closeness) => weakest - (TextLengthRoom * (1 - closeness));

    /// <summary>As the search for whole words sees it, so "log" is no word in "my_log".</summary>
    private static bool IsEdgeWordChar(char c)
    {
        if (c < 0x80)
        {
            return c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '_';
        }

        return char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is UnicodeCategory.ConnectorPunctuation
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
    }

    private static Word[] Compile(string? search, bool sounds)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return [];
        }

        var result = new List<Word>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var folded = FuzzyFold.Fold(raw);

            // Folding may leave white space behind (a line separator inside a word folds to a space): split once more.
            foreach (var part in folded.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (seen.Add(part))
                {
                    result.Add(new Word(part, sounds));
                    if (result.Count == Storage.SearchIndex.MaxWords)
                    {
                        return [.. result];
                    }
                }
            }
        }

        return [.. result];
    }

    private static string Signature(Word[] words) => string.Join(' ', words.Select(w => w.Text));

    private double QueryQuality(Word[] query, FuzzyText text, int textLength, bool sounds, string? pinyinText = null)
    {
        // Rules out most texts before any of them is scanned.
        foreach (var word in query)
        {
            if ((word.Mask & text.Mask) != word.Mask && !CouldBeClose(word, text) && !(sounds && word.Sound is not null)
                && !(pinyinText is not null && PinyinMatcher.IsPinyinWord(word.Text)))
            {
                return 0;
            }
        }

        Span<double> found = stackalloc double[query.Length];
        for (int i = 0; i < query.Length; i++)
        {
            found[i] = AsTyped(query[i], text);
        }

        double weakest = 1;
        for (int i = 0; i < query.Length; i++)
        {
            double quality = found[i];
            if (quality == 0)
            {
                quality = Close(query[i], text);
                if (quality == 0 && sounds)
                {
                    quality = SoundsAlike(query[i], text);
                }

                if (quality == 0 && pinyinText is not null && PinyinMatcher.IsPinyinWord(query[i].Text)
                    && PinyinMatcher.Contains(pinyinText, query[i].Text, matchCase: false, wholeWord))
                {
                    quality = PinyinQuality;
                }

                if (quality == 0)
                {
                    return 0;
                }
            }

            weakest = Math.Min(weakest, quality);
        }

        return TextQuality(weakest, Closeness(QueryLength(query), textLength));
    }

    private static int QueryLength(Word[] query)
    {
        int length = query.Length - 1;
        foreach (var word in query)
        {
            length += word.Text.Length;
        }

        return length;
    }

    private static int TrimmedLength(FuzzyText text)
    {
        var chars = text.Chars;
        int start = 0;
        int end = chars.Length;
        while (start < end && char.IsWhiteSpace(chars[start]))
        {
            start++;
        }

        while (end > start && char.IsWhiteSpace(chars[end - 1]))
        {
            end--;
        }

        return end - start;
    }

    /// <summary>Grows to the whole words it lies in, so that "test" in "testament" counts nine letters.</summary>
    private static int WidenedLength(FuzzyText text, int start, int end)
    {
        // Mirrors IsEdgeStart and IsEdgeEnd: a match whose edge character is no word character already ends at an edge.
        if (start < text.Length && IsEdgeWordChar(text[start]))
        {
            while (start > 0 && IsEdgeWordChar(text[start - 1]))
            {
                start--;
            }
        }

        if (end > 0 && IsEdgeWordChar(text[end - 1]))
        {
            while (end < text.Length && IsEdgeWordChar(text[end]))
            {
                end++;
            }
        }

        return end - start;
    }

    private static double MatchQuality(double level, Word word, FuzzyText text, int start, int end) =>
        WordQuality(level, Closeness(word.Text.Length, WidenedLength(text, start, end)));

    private double AsTyped(Word word, FuzzyText text)
    {
        if ((word.Mask & text.Mask) != word.Mask || word.Text.Length > text.Length)
        {
            return 0;
        }

        var chars = text.Chars;
        var needle = word.Text.AsSpan();
        double best = 0;

        // Every place until the word stands alone, which nothing beats. Each look goes on one character later, so that overlaps
        // count.
        for (int from = 0; from <= chars.Length - needle.Length;)
        {
            int at = chars[from..].IndexOf(needle);
            if (at < 0)
            {
                break;
            }

            at += from;
            bool start = IsEdgeStart(text, at);
            bool end = IsEdgeEnd(text, at + needle.Length);
            double level = start && end ? WholeWordQuality
                : wholeWord ? 0
                : start || text.IsHumpStart(at) ? WordStartQuality
                : InsideQuality;
            if (level > best)
            {
                best = Math.Max(best, MatchQuality(level, word, text, at, at + needle.Length));
                if (best >= WholeWordQuality)
                {
                    break;
                }
            }

            from = at + 1;
        }

        return best;
    }

    private double Close(Word word, FuzzyText text)
    {
        if (word.Letters.Length < 2 || word.Text.Length > MaxCloseWordLength)
        {
            return 0;
        }

        // Typos may replace letters the text lacks, one edit each; the shapes (joined, humps, in order) need every letter.
        bool shapes = (word.LettersMask & text.Mask) == word.LettersMask;
        bool typos = word.MaxTypos > 0 && FuzzyText.IsWordChar(word.Text[0]) && Absent(word, text) <= word.MaxTypos;
        if (!shapes && !typos)
        {
            return 0;
        }

        char firstLetter = word.Letters[0];
        char firstChar = word.Text[0];
        double best = 0;
        var anchors = text.Anchors;
        for (int k = 0; k < anchors.Count; k++)
        {
            int a = anchors[k];
            char c = text[a];
            if ((c != firstLetter && c != firstChar) || (wholeWord && !IsEdgeStart(text, a)))
            {
                continue;
            }

            // The length only lowers a level, so a shape whose level is no better cannot win.
            if (shapes && c == firstLetter)
            {
                int end;
                if (best < JoinedQuality && (end = Joined(word, text, a)) > a)
                {
                    best = Math.Max(best, MatchQuality(JoinedQuality, word, text, a, end));
                }

                if (best < HumpsQuality && word.Letters.Length >= MinAbbreviationLength && (end = Humps(word.Letters, text, a)) > a)
                {
                    best = Math.Max(best, MatchQuality(HumpsQuality, word, text, a, end));
                }

                if (best < InOrderQuality && word.Letters.Length >= MinAbbreviationLength && (end = InOrder(word.Letters, text, a)) > a)
                {
                    best = Math.Max(best, MatchQuality(InOrderQuality, word, text, a, end));
                }
            }

            if (typos && best < OneTypoQuality && c == firstChar)
            {
                int distance = Typos(word.Text, word.MaxTypos, text, a, out int matched);
                if (distance >= 0)
                {
                    best = Math.Max(best, MatchQuality(distance <= 1 ? OneTypoQuality : TwoTyposQuality, word, text, a, a + matched));
                }
            }

            if (best >= OneTypoQuality)
            {
                break; // the best a close spelling can be: the top level, exactly as long as the word
            }
        }

        return best;
    }

    private static bool CouldBeClose(Word word, FuzzyText text) =>
        word.Letters.Length >= 2 && word.Text.Length <= MaxCloseWordLength
        && ((word.LettersMask & text.Mask) == word.LettersMask || (word.MaxTypos > 0 && Absent(word, text) <= word.MaxTypos));

    private static int Absent(Word word, FuzzyText text)
    {
        int absent = 0;
        foreach (char c in word.Text)
        {
            if ((FuzzyText.CharBit(c) & text.Mask) == 0)
            {
                absent++;
            }
        }

        return absent;
    }

    /// <returns>The place after the last letter, or -1.</returns>
    private int Joined(Word word, FuzzyText text, int start)
    {
        var letters = word.Letters;
        int j = start;
        bool skipped = false;
        for (int i = 0; i < letters.Length;)
        {
            if (j >= text.Length)
            {
                return -1;
            }

            char t = text[j];
            if (t == letters[i])
            {
                i++;
                j++;
                continue;
            }

            if (i > 0 && !FuzzyText.IsWordChar(t))
            {
                // A run of separators between two letters of the text: skipped, if short and followed by a letter.
                int run = 0;
                while (j < text.Length && !FuzzyText.IsWordChar(text[j]))
                {
                    if (++run > MaxSeparatorRun)
                    {
                        return -1;
                    }

                    j++;
                }

                skipped = true;
                continue;
            }

            return -1;
        }

        bool queryHadSeparators = letters.Length != word.Text.Length;
        return (skipped || queryHadSeparators) && (!wholeWord || IsEdgeEnd(text, j)) ? j : -1;
    }

    /// <returns>The place after the last letter, or -1.</returns>
    private int Humps(string letters, FuzzyText text, int start)
    {
        var anchors = text.Anchors;

        // The run the letters must stay in: up to the first white space, and no further than the span's limit.
        int end = Math.Min(text.Length, start + Math.Max(4 * letters.Length, 24) + 1);
        for (int j = start; j < end; j++)
        {
            if (char.IsWhiteSpace(text[j]))
            {
                end = j;
                break;
            }
        }

        int budget = HumpBudget;
        int matchedEnd = -1;
        return Step(1, start, jumped: false) ? matchedEnd : -1;

        // Goes on in the hump first, then tries each later one.
        bool Step(int i, int previous, bool jumped)
        {
            if (i == letters.Length)
            {
                if (jumped && (!wholeWord || IsEdgeEnd(text, previous + 1)))
                {
                    matchedEnd = previous + 1;
                    return true;
                }

                return false;
            }

            if (--budget < 0)
            {
                return false;
            }

            char c = letters[i];
            int next = previous + 1;
            if (next < end && text[next] == c && Step(i + 1, next, jumped || text.IsHumpStart(next)))
            {
                return true;
            }

            // The first hump after the previous letter (anchors are sorted), then the rest, up to the run's end.
            int k = FirstAnchorAfter(anchors, previous);
            for (; k < anchors.Count && anchors[k] < end; k++)
            {
                int h = anchors[k];
                if (h != next && text[h] == c && Step(i + 1, h, jumped: true))
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <returns>The place after the last letter, or -1.</returns>
    private int InOrder(string letters, FuzzyText text, int start)
    {
        int window = Math.Max(2 * letters.Length, letters.Length + 3);
        int j = start + 1;
        for (int i = 1; i < letters.Length; i++)
        {
            while (true)
            {
                if (j >= text.Length || j - start >= window)
                {
                    return -1;
                }

                char t = text[j++];
                if (char.IsWhiteSpace(t))
                {
                    return -1;
                }

                if (t == letters[i])
                {
                    break;
                }
            }
        }

        return !wholeWord || IsEdgeEnd(text, j) ? j : -1;
    }

    /// <summary>A word with a mistake also matches the beginning of a longer one, "colour" in "colorful".</summary>
    /// <returns>The number of mistakes, or -1 when there are more than allowed.</returns>
    private int Typos(string word, int maxTypos, FuzzyText text, int start, out int matched)
    {
        const int Infinity = 1 << 20;
        matched = 0;
        int n = word.Length;
        int m = Math.Min(n + maxTypos, text.Length - start);
        if (m < n - maxTypos)
        {
            return -1;
        }

        Span<int> rows = stackalloc int[3 * (m + 1)];
        var older = rows[..(m + 1)];
        var previous = rows.Slice(m + 1, m + 1);
        var current = rows.Slice(2 * (m + 1), m + 1);
        for (int j = 0; j <= m; j++)
        {
            previous[j] = j <= maxTypos ? j : Infinity;
        }

        for (int i = 1; i <= n; i++)
        {
            current.Fill(Infinity);
            int low = Math.Max(1, i - maxTypos);
            int high = Math.Min(m, i + maxTypos);
            int rowMin = Infinity;
            if (i <= maxTypos)
            {
                current[0] = i;
                rowMin = i;
            }

            char w = word[i - 1];
            for (int j = low; j <= high; j++)
            {
                char t = text[start + j - 1];
                int value = Math.Min(Math.Min(previous[j] + 1, current[j - 1] + 1), previous[j - 1] + (w == t ? 0 : 1));
                if (i > 1 && j > 1 && w == text[start + j - 2] && word[i - 2] == t)
                {
                    value = Math.Min(value, older[j - 2] + 1);
                }

                current[j] = value;
                rowMin = Math.Min(rowMin, value);
            }

            if (rowMin > maxTypos)
            {
                return -1;
            }

            var spare = older;
            older = previous;
            previous = current;
            current = spare;
        }

        // Among ends with equally few mistakes, the one closest to the word's length.
        int best = Infinity;
        double bestCloseness = -1;
        for (int j = Math.Max(1, n - maxTypos); j <= Math.Min(m, n + maxTypos); j++)
        {
            int distance = previous[j];
            if (distance > maxTypos || distance > best || (wholeWord && !IsEdgeEnd(text, start + j)))
            {
                continue;
            }

            double closeness = Closeness(n, WidenedLength(text, start, start + j));
            if (distance < best || closeness > bestCloseness)
            {
                best = distance;
                bestCloseness = closeness;
                matched = j;
            }
        }

        return best <= maxTypos ? best : -1;
    }

    private static double SoundsAlike(Word word, FuzzyText text)
    {
        if (word.Sound is not { } sound)
        {
            return 0;
        }

        // Words much shorter or longer than the search's cannot share its sounds in practice; their keys are not built.
        int shortest = Math.Max(2, word.Letters.Length - 3);
        int longest = word.Letters.Length + 3;
        var chars = text.Chars;
        double best = 0;
        for (int i = 0; i < chars.Length;)
        {
            if (!IsAsciiLetter(chars[i]))
            {
                i++;
                continue;
            }

            int end = i + 1;
            while (end < chars.Length && IsAsciiLetter(chars[end]))
            {
                end++;
            }

            // A whole word: no letter or digit right before or after it ("smith2" is not a word "smith").
            bool whole = (i == 0 || !FuzzyText.IsWordChar(chars[i - 1])) && (end == chars.Length || !FuzzyText.IsWordChar(chars[end]));
            int length = end - i;
            if (whole && length >= shortest && length <= longest && Metaphone.Matches(chars[i..end], sound))
            {
                // A word that sounds alike and is as long as the search's is the best this level gives: the scan stops.
                best = Math.Max(best, MatchQuality(SoundsAlikeQuality, word, text, i, end));
                if (best >= SoundsAlikeQuality)
                {
                    break;
                }
            }

            i = end;
        }

        return best;
    }

    private static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z';

    private static int FirstAnchorAfter(IReadOnlyList<int> anchors, int position)
    {
        int low = 0, high = anchors.Count;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (anchors[middle] <= position)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private static bool IsEdgeStart(FuzzyText text, int index) =>
        index == 0 || index >= text.Length || !IsEdgeWordChar(text[index - 1]) || !IsEdgeWordChar(text[index]);

    private static bool IsEdgeEnd(FuzzyText text, int end) =>
        end >= text.Length || end == 0 || !IsEdgeWordChar(text[end]) || !IsEdgeWordChar(text[end - 1]);

    private sealed class Word
    {
        public Word(string text, bool sounds)
        {
            Text = text;
            Letters = new string(text.Where(FuzzyText.IsWordChar).ToArray());
            MaxTypos = Letters.Length >= TwoTyposLength ? 2 : Letters.Length >= OneTypoLength ? 1 : 0;
            foreach (char c in text)
            {
                Mask |= FuzzyText.CharBit(c);
            }

            foreach (char c in Letters)
            {
                LettersMask |= FuzzyText.CharBit(c);
            }

            if (sounds && Letters.Length >= MinSoundLength && Letters.All(IsAsciiLetter))
            {
                var key = Metaphone.Encode(Letters);
                Sound = key.Length >= MinSoundKeyLength ? key : null;
            }
        }

        public string Text { get; }

        public string Letters { get; }

        public int MaxTypos { get; }

        public ulong Mask { get; }

        public ulong LettersMask { get; }

        public string? Sound { get; }
    }
}
