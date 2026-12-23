using System.Buffers;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Search;

namespace BetterClipboard.Core.Storage;

/// <summary>Whether a text matches exactly; the index only narrows down which texts are looked at.</summary>
public sealed class SearchMatcher
{
    public static readonly TimeSpan MatchTimeout = TimeSpan.FromMilliseconds(250);

    private const double SoundsAlike = 0.8;

    private readonly string[] terms;

    private readonly StringComparison comparison;

    private readonly Regex? regex;

    private readonly bool wholeWord;

    private readonly string pattern;

    private readonly FuzzyMatcher? fuzzy;

    private readonly bool pinyin;

    private SearchMatcher(SearchOptions options, string[] terms, Regex? regex, string pattern, FuzzyMatcher? fuzzy = null)
    {
        Options = options;
        this.terms = terms;
        this.regex = regex;
        this.pattern = pattern;
        this.fuzzy = fuzzy;
        comparison = options.HasFlag(SearchOptions.MatchCase) ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        wholeWord = options.HasFlag(SearchOptions.WholeWord);
        pinyin = options.HasFlag(SearchOptions.Pinyin);
    }

    public SearchOptions Options { get; }

    public bool IsFuzzy => fuzzy is not null;

    public bool HasPinyinTerms => pinyin && terms.Any(term => PinyinMatcher.IsPinyinWord(term));

    public bool HasChineseTerms => terms.Any(term => term.AsSpan().ContainsAnyInRange('\u4E00', '\u9FFF'));

    /// <summary>Whether better matches come first; otherwise every match is as good as another.</summary>
    public bool IsRanked => IsFuzzy || HasPinyinTerms;

    /// <returns>Null when there is nothing to search for.</returns>
    public static SearchMatcher? Create(string? search, SearchOptions options) => Create(search, options, null);

    /// <returns>Null when there is nothing to search for.</returns>
    public static SearchMatcher? Create(string? search, SearchOptions options, IReadOnlyList<string>? alternates)
    {
        if (string.IsNullOrWhiteSpace(search))
        {
            return null;
        }

        if (options.HasFlag(SearchOptions.Fuzzy))
        {
            // FUZZ forgives case by folding and is no pattern: those two toggles mean nothing with it.
            var fuzzyMatcher = FuzzyMatcher.Create(search, options.HasFlag(SearchOptions.WholeWord), alternates, options.HasFlag(SearchOptions.Pinyin));
            return fuzzyMatcher is null ? null : new SearchMatcher(options, [], null, search, fuzzyMatcher);
        }

        if (!options.HasFlag(SearchOptions.Regex))
        {
            return new SearchMatcher(options, SearchIndex.Words(search, options.HasFlag(SearchOptions.MatchCase)), null, search);
        }

        var regexOptions = RegexOptions.CultureInvariant | RegexOptions.Multiline;
        if (!options.HasFlag(SearchOptions.MatchCase))
        {
            regexOptions |= RegexOptions.IgnoreCase;
        }

        Regex regex;
        try
        {
            // Linear time in the text, so no timeout: whatever the user types, one entry costs at most a scan.
            regex = new Regex(search, regexOptions | RegexOptions.NonBacktracking);
        }
        catch (NotSupportedException)
        {
            // The linear engine cannot run this one, so a pattern that never ends is stopped by the timeout.
            regex = new Regex(search, regexOptions, MatchTimeout);
        }
        catch (RegexParseException ex)
        {
            throw new SearchPatternException(search, ReasonOf(ex), ex.Offset, ex);
        }
        catch (ArgumentException ex)
        {
            // Not a parse error with a position (e.g. a pattern the runtime rejects as a whole).
            throw new SearchPatternException(search, ex.Message, -1, ex);
        }

        return new SearchMatcher(options, [], regex, search);
    }

    public bool IsMatch(string? text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (fuzzy is not null)
        {
            return fuzzy.Quality(text) > 0;
        }

        if (regex is null)
        {
            foreach (var term in terms)
            {
                if (!ContainsTerm(text, term) && !(pinyin && PinyinMatcher.Contains(text, term, MatchCase, wholeWord)))
                {
                    return false;
                }
            }

            return true;
        }

        try
        {
            return MatchesPattern(text);
        }
        catch (RegexMatchTimeoutException ex)
        {
            throw new SearchTooSlowException(pattern, ex);
        }
    }

    public IReadOnlyList<TextSpan> MatchSpans(string? text)
    {
        var spans = new List<TextSpan>();
        if (string.IsNullOrEmpty(text))
        {
            return spans;
        }

        if (regex is not null)
        {
            RegexSpans(text, spans);
        }
        else if (fuzzy is not null)
        {
            FuzzySpans(text, spans);
        }
        else
        {
            foreach (var term in terms)
            {
                int before = spans.Count;
                for (int at = text.IndexOf(term, comparison); at >= 0;)
                {
                    bool hit = !wholeWord || IsWholeWord(text, at, term.Length);
                    if (hit)
                    {
                        spans.Add(new TextSpan(at, term.Length));
                    }

                    at = text.IndexOf(term, at + (hit ? term.Length : 1), comparison);
                }

                AddPinyinSpans(text, term, before, spans);
            }
        }

        spans.Sort((x, y) => x.Start.CompareTo(y.Start));
        var merged = new List<TextSpan>(spans.Count);
        foreach (var span in spans)
        {
            if (merged.Count > 0 && merged[^1] is var (start, length) && span.Start <= start + length)
            {
                merged[^1] = new TextSpan(start, Math.Max(start + length, span.Start + span.Length) - start);
            }
            else
            {
                merged.Add(span);
            }
        }

        return merged;
    }

    private void AddPinyinSpans(string text, string word, int spansBefore, List<TextSpan> spans)
    {
        if (pinyin && spans.Count == spansBefore)
        {
            spans.AddRange(PinyinMatcher.Spans(text, word, MatchCase, wholeWord));
        }
    }

    private void RegexSpans(string text, List<TextSpan> spans)
    {
        var input = text;
        List<int>? origin = null;
        if (text.Contains('\r'))
        {
            var builder = new StringBuilder(text.Length);
            origin = new List<int>(text.Length + 1);
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] != '\r' || i + 1 == text.Length || text[i + 1] != '\n')
                {
                    builder.Append(text[i] == '\r' ? '\n' : text[i]);
                    origin.Add(i);
                }
            }

            origin.Add(text.Length);
            input = builder.ToString();
        }

        int OriginalIndex(int index) => origin?[index] ?? index;
        try
        {
            for (var match = regex!.Match(input); match.Success; match = match.NextMatch())
            {
                if (match.Length > 0 && (!wholeWord || IsWholeWord(input, match.Index, match.Length)))
                {
                    int start = OriginalIndex(match.Index);
                    spans.Add(new TextSpan(start, OriginalIndex(match.Index + match.Length - 1) + 1 - start));
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
        }
    }

    private void FuzzySpans(string text, List<TextSpan> spans)
    {
        var folded = new StringBuilder(text.Length);
        var starts = new List<int>(text.Length);
        var ends = new List<int>(text.Length);
        for (int i = 0, length = 1; i < text.Length; i += length)
        {
            length = char.IsSurrogatePair(text, i) ? 2 : 1;
            foreach (char c in length == 2 ? FuzzyFold.FoldSupplementary(text.Substring(i, 2)) : FuzzyFold.FoldChar(text[i]))
            {
                folded.Append(c);
                starts.Add(i);
                ends.Add(i + length);
            }
        }

        var haystack = folded.ToString();
        foreach (var word in fuzzy!.Words)
        {
            int before = spans.Count;
            for (int at = haystack.IndexOf(word, StringComparison.Ordinal); at >= 0;)
            {
                int start = starts[at];
                int end = ends[at + word.Length - 1];
                bool hit = !wholeWord || IsWholeWord(text, start, end - start);
                if (hit)
                {
                    spans.Add(new TextSpan(start, end - start));
                }

                at = haystack.IndexOf(word, at + (hit ? word.Length : 1), StringComparison.Ordinal);
            }

            AddPinyinSpans(text, word, before, spans);
        }
    }

    private bool MatchCase => comparison == StringComparison.Ordinal;

    public double Quality(string? text, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return string.IsNullOrEmpty(text) ? 0
            : fuzzy is not null ? fuzzy.Quality(text)
            : regex is null && terms.All(term => ContainsTerm(text, term)) ? 1
            : IsMatch(text, cancellationToken) ? (regex is null ? SoundsAlike : 1)
            : 0;
    }

    /// <summary>The better of both; words may also be found some in the title and some in the text.</summary>
    public double Quality(string title, string? text, CancellationToken cancellationToken)
    {
        double best = Math.Max(Quality(text, cancellationToken), Quality(title, cancellationToken));
        return best > 0 || title.Length == 0 || regex is not null ? best : Quality($"{title}\n{text}", cancellationToken);
    }

    /// <summary>Where the word itself starts or ends with a sign, that side is always free: "-v" is a word in "run -v".</summary>
    public static bool IsWholeWord(string text, int index, int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, text.Length - index);

        int end = index + length;
        bool left = index == 0
            || !IsWordRune(RuneEndingAt(text, index))
            || (length > 0 && !IsWordRune(RuneStartingAt(text, index)));
        bool right = end == text.Length
            || !IsWordRune(RuneStartingAt(text, end))
            || (length > 0 && !IsWordRune(RuneEndingAt(text, end)));
        return left && right;
    }

    private bool ContainsTerm(string text, string term)
    {
        if (!wholeWord)
        {
            return text.Contains(term, comparison);
        }

        // Every place until one stands alone. Each look goes on one character later, so that overlaps count.
        for (int at = text.IndexOf(term, comparison); at >= 0; at = text.IndexOf(term, at + 1, comparison))
        {
            if (IsWholeWord(text, at, term.Length))
            {
                return true;
            }
        }

        return false;
    }

    private bool MatchesPattern(string text)
    {
        // .NET sees the end of a line only before "\n".
        var input = text.Contains('\r') ? text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : text;
        if (!wholeWord)
        {
            return regex!.IsMatch(input);
        }

        // Goes on after the last match: one character later each time would take forever on long ones.
        for (var match = regex!.Match(input); match.Success; match = match.NextMatch())
        {
            if (IsWholeWord(input, match.Index, match.Length))
            {
                return true;
            }
        }

        return false;
    }

    private static Rune RuneStartingAt(string text, int index) =>
        Rune.DecodeFromUtf16(text.AsSpan(index), out var rune, out _) == OperationStatus.Done ? rune : Rune.ReplacementChar;

    private static Rune RuneEndingAt(string text, int index) =>
        Rune.DecodeLastFromUtf16(text.AsSpan(0, index), out var rune, out _) == OperationStatus.Done ? rune : Rune.ReplacementChar;

    private static bool IsWordRune(Rune rune) => Rune.GetUnicodeCategory(rune) switch
    {
        UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
            or UnicodeCategory.DecimalDigitNumber
            or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.ConnectorPunctuation => true,
        _ => false,
    };

    private static string ReasonOf(RegexParseException ex)
    {
        // A runtime in another language may word it differently; then the whole message stays.
        var marker = $" at offset {ex.Offset.ToString(CultureInfo.InvariantCulture)}. ";
        int at = ex.Message.IndexOf(marker, StringComparison.Ordinal);
        return at >= 0 ? ex.Message[(at + marker.Length)..].Trim() : ex.Message;
    }
}
