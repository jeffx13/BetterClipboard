using System.Globalization;
using System.Text;

namespace BetterClipboard.Core.Storage;

/// <summary>What the index of three-letter parts can say about a typed search.</summary>
internal static class SearchIndex
{
    public const int MaxWords = 8;

    /// <summary>The typed words, each once. A search has no more than eight.</summary>
    public static string[] Words(string search, bool matchCase) =>
    [
        .. search.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Distinct(matchCase ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase)
            .Take(MaxWords),
    ];

    /// <summary>The expression every text with the typed words fulfils; null when the index cannot narrow the search.</summary>
    public static string? ExpressionFor(string search, SearchOptions options)
    {
        if (options.HasFlag(SearchOptions.Fuzzy) || options.HasFlag(SearchOptions.Regex))
        {
            return null;
        }

        var expression = new StringBuilder();
        foreach (string word in Words(search, options.HasFlag(SearchOptions.MatchCase)).Where(word => new StringInfo(word).LengthInTextElements >= 3))
        {
            expression.Append(expression.Length > 0 ? " AND " : string.Empty).Append('"').Append(word.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
        }

        return expression.Length > 0 ? expression.ToString() : null;
    }
}
