using System.Text.RegularExpressions;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Presentation;

/// <summary>Finds a search inside one text, with the panel's search options.</summary>
public sealed class TextFinder
{
    private readonly SearchMatcher? phrase;
    private readonly SearchMatcher search;

    private TextFinder(SearchMatcher? phrase, SearchMatcher search)
    {
        this.phrase = phrase;
        this.search = search;
    }

    /// <returns>Null when there is nothing to search for.</returns>
    /// <exception cref="SearchPatternException">The search is meant as a regular expression and is none.</exception>
    public static TextFinder? Create(string typed, SearchOptions options)
    {
        if (SearchMatcher.Create(typed, options) is not { } search)
        {
            return null;
        }

        string[] words = options.HasFlag(SearchOptions.Regex) ? [] : typed.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var asWritten = (options & (SearchOptions.MatchCase | SearchOptions.WholeWord)) | SearchOptions.Regex;
        return new(words.Length > 1 ? SearchMatcher.Create(string.Join(@"\s+", words.Select(Regex.Escape)), asWritten) : null, search);
    }

    /// <summary>Where the words stand together; where they never do, each of them, as in the panel's list.</summary>
    public IReadOnlyList<TextSpan> FindIn(string text) => phrase?.MatchSpans(text) is { Count: > 0 } together ? together : search.MatchSpans(text);

    /// <summary>The hit to go to from a selection. After the last one comes the first.</summary>
    /// <param name="direction">1 to the next hit, -1 to the previous one, 0 to the first one from where the selection begins.</param>
    /// <returns>Its place among the hits, or -1 when there are none.</returns>
    public static int Step(IReadOnlyList<TextSpan> hits, int start, int end, int direction)
    {
        if (hits.Count == 0)
        {
            return -1;
        }

        int from = direction > 0 ? end : start;
        int following = 0;
        while (following < hits.Count && (direction < 0 ? hits[following].Start + hits[following].Length <= from : hits[following].Start < from))
        {
            following++;
        }

        return ((direction < 0 ? following - 1 : following) + hits.Count) % hits.Count;
    }
}
