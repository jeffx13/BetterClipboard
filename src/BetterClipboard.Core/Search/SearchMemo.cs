using System.Collections.Concurrent;

namespace BetterClipboard.Core.Search;

/// <summary>How well each row matched the last search, so that the next page of its results does not compare every text again.</summary>
internal sealed class SearchMemo(string search)
{
    // Numbers instead of texts: there may be as many rows as the history has entries.
    private readonly ConcurrentDictionary<long, (long Stamp, double Quality)> rows = new();

    public string Search { get; } = search;

    /// <returns>Null for a row not looked at yet, or changed since.</returns>
    public double? Known(long row, long stamp) => rows.TryGetValue(row, out var known) && known.Stamp == stamp ? known.Quality : null;

    public double? QualityOf(long row) => rows.TryGetValue(row, out var known) ? known.Quality : null;

    public double Keep(long row, long stamp, double quality)
    {
        rows[row] = (stamp, quality);
        return quality;
    }

    public static long StampOf(string content, string title) =>
        ((long)string.GetHashCode(content, StringComparison.Ordinal) << 32) ^ (uint)string.GetHashCode(title, StringComparison.Ordinal);
}
