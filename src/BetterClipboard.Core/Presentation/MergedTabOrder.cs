using BetterClipboard.Core.Model;
using BetterClipboard.Core.Search;

namespace BetterClipboard.Core.Presentation;

/// <summary>Puts the history's items of a tab in between another program's, one page of these after the other.</summary>
public sealed class MergedTabOrder<TItem>
    where TItem : class
{
    private readonly Func<TItem, string> hashOf;
    private readonly Func<TItem, DateTimeOffset?> timeOf;
    private readonly SearchRanking? ranking;
    private readonly Func<TItem, double>? qualityOf;
    private readonly List<(ClipEntry Entry, long Key)> entries;
    private readonly Dictionary<string, ClipEntry> byHash;
    private readonly HashSet<string> placed = new(StringComparer.Ordinal);
    private int next;

    /// <param name="timeOf">Null when the program does not tell.</param>
    public MergedTabOrder(
        IEnumerable<ClipEntry> stored,
        bool pinnedFirst,
        Func<TItem, string> hashOf,
        Func<TItem, DateTimeOffset?> timeOf,
        SearchRanking? ranking = null,
        Func<TItem, double>? qualityOf = null)
    {
        this.hashOf = hashOf;
        this.timeOf = timeOf;
        this.ranking = ranking;
        this.qualityOf = qualityOf;
        entries = [.. stored.Select(entry => (entry, KeyOf(entry))).OrderByDescending(e => e.Item2).ThenByDescending(e => e.entry.LastUsedUtc)];
        byHash = entries.ToDictionary(e => e.Entry.ContentHash, e => e.Entry, StringComparer.Ordinal);

        long KeyOf(ClipEntry entry) =>
            ranking is not null ? ranking.Key(entry.SearchQuality ?? 0, entry.IsPinned, entry.LastUsedUtc)
            : pinnedFirst && entry.IsPinned ? long.MaxValue
            : entry.LastUsedUtc.UtcTicks;
    }

    public IReadOnlyList<MergedTabRow<TItem>> Next(IReadOnlyList<TItem> items, bool last, DateTimeOffset? newestItemUtc = null)
    {
        var rows = new List<MergedTabRow<TItem>>(items.Count);
        if (ranking is null)
        {
            // Places the pinned entries too: their key is above every time.
            PlaceDownTo(rows, newestItemUtc?.UtcTicks ?? long.MaxValue);
        }

        var keyed = items.Select(item => (Item: item, Time: timeOf(item)))
            .Select(known => (known.Item, known.Time, Key: ranking is null
                ? known.Time?.UtcTicks
                : ranking.Key(qualityOf!(known.Item), pinned: false, known.Time ?? newestItemUtc ?? DateTimeOffset.MaxValue)));
        foreach (var (item, time, key) in ranking is null ? keyed : keyed.OrderByDescending(k => k.Key))
        {
            if (key is { } from)
            {
                PlaceDownTo(rows, from);
            }

            string hash = hashOf(item);
            if (placed.Add(hash))
            {
                rows.Add(byHash.TryGetValue(hash, out var twin)
                    ? new MergedTabRow<TItem>(twin, null, time > twin.LastUsedUtc ? time : twin.LastUsedUtc)
                    : new MergedTabRow<TItem>(null, item, time));
            }
        }

        if (last)
        {
            PlaceDownTo(rows, long.MinValue);
        }

        return rows;
    }

    private void PlaceDownTo(List<MergedTabRow<TItem>> rows, long key)
    {
        for (; next < entries.Count && entries[next].Key >= key; next++)
        {
            var entry = entries[next].Entry;
            if (placed.Add(entry.ContentHash))
            {
                rows.Add(new MergedTabRow<TItem>(entry, null, entry.LastUsedUtc));
            }
        }
    }
}

public sealed record MergedTabRow<TItem>(ClipEntry? Entry, TItem? Item, DateTimeOffset? Time)
    where TItem : class;
