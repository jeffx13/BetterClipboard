using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Tests;

public sealed class MergedTabOrderTests
{
    private static readonly DateTimeOffset Now = TestData.Now;

    [Fact]
    public void AnOldKeptEntry_NoLongerLeads()
    {
        var rows = Order([Entry(1, "old prompt", Now.AddDays(-3))])
            .Next([Item("sent 1 min ago", Now.AddMinutes(-1)), Item("sent 1 h ago", Now.AddHours(-1)), Item("sent 4 days ago", Now.AddDays(-4))], last: true);

        Assert.Equal(["sent 1 min ago", "sent 1 h ago", "#1", "sent 4 days ago"], Describe(rows));
        Assert.Equal(Now.AddDays(-3), rows[2].Time);
        Assert.Equal(Now.AddMinutes(-1), rows[0].Time);
    }

    [Fact]
    public void ARecentlyUsedEntry_Leads()
    {
        var rows = Order([Entry(1, "pasted just now", Now), Entry(2, "pasted an hour ago", Now.AddHours(-1))])
            .Next([Item("sent 1 min ago", Now.AddMinutes(-1)), Item("sent 2 h ago", Now.AddHours(-2))], last: true);

        Assert.Equal(["#1", "sent 1 min ago", "#2", "sent 2 h ago"], Describe(rows));
    }

    [Fact]
    public void ATwin_ShowsOnceAtTheNewerTime()
    {
        var keptLongAgo = Entry(1, "continue", Now.AddDays(-2));
        var usedLately = Entry(2, "commit", Now.AddMinutes(-2));
        var rows = Order([keptLongAgo, usedLately])
            .Next([Item("continue", Now.AddMinutes(-5)), Item("other", Now.AddMinutes(-30)), Item("commit", Now.AddHours(-1))], last: true);

        Assert.Equal(["#2", "#1", "other"], Describe(rows));
        Assert.Equal(Now.AddMinutes(-2), rows[0].Time);
        Assert.Equal(Now.AddMinutes(-5), rows[1].Time);
        Assert.Same(keptLongAgo, rows[1].Entry);
    }

    [Fact]
    public void PinnedEntries_LeadOnlyWhenAsked()
    {
        var olderPin = Entry(1, "pinned long ago", Now.AddDays(-30), pinned: true);
        var newerPin = Entry(2, "pinned yesterday", Now.AddDays(-1), pinned: true);
        IReadOnlyList<AppItem> items = [Item("new", Now), Item("pinned long ago", Now.AddMinutes(-1)), Item("old", Now.AddDays(-10))];

        Assert.Equal(["#2", "#1", "new", "old"], Describe(Order([olderPin, newerPin], pinnedFirst: true).Next(items, last: true)));

        // Off: the long-ago pin's twin (sent a minute ago) places it, the other pin goes by its own use.
        Assert.Equal(["new", "#1", "#2", "old"], Describe(Order([olderPin, newerPin], pinnedFirst: false).Next(items, last: true)));
    }

    [Fact]
    public void EqualTimes_TheEntryComesFirst()
    {
        var rows = Order([Entry(1, "kept", Now)]).Next([Item("sent", Now)], last: true);
        Assert.Equal(["#1", "sent"], Describe(rows));
    }

    [Fact]
    public void Pages_PlaceEachEntryOnThePageItsTimeFallsOn()
    {
        var order = Order([Entry(1, "kept 10 min ago", Now.AddMinutes(-10)), Entry(2, "kept last year", Now.AddYears(-1))]);

        var first = order.Next([Item("a", Now.AddMinutes(-1)), Item("b", Now.AddMinutes(-3))], last: false);
        Assert.Equal(["a", "b"], Describe(first));

        var second = order.Next([Item("c", Now.AddMinutes(-5)), Item("d", Now.AddMinutes(-20))], last: false);
        Assert.Equal(["c", "#1", "d"], Describe(second));

        var last = order.Next([Item("e", Now.AddDays(-2))], last: true);
        Assert.Equal(["e", "#2"], Describe(last));

        // Nothing is left for a page after the last one.
        Assert.Equal(["f"], Describe(order.Next([Item("f", Now.AddDays(-3))], last: true)));
    }

    [Fact]
    public void ATwinOnALaterPage_PlacesItsEntryThere()
    {
        var order = Order([Entry(1, "continue", Now.AddDays(-1)), Entry(2, "status", Now.AddMinutes(-1))]);

        Assert.Equal(["#2", "a"], Describe(order.Next([Item("a", Now.AddMinutes(-30))], last: false)));
        var second = order.Next([Item("status", Now.AddHours(-1)), Item("continue", Now.AddHours(-2)), Item("b", Now.AddHours(-3))], last: true);
        Assert.Equal(["#1", "b"], Describe(second));
        Assert.Equal(Now.AddHours(-2), second[0].Time);
    }

    [Fact]
    public void ItemsWithoutTimes_KeepTheirOrder()
    {
        var atTwin = Entry(1, "b", Now.AddDays(-1));
        var usedAfterNewest = Entry(2, "used from the panel", Now.AddMinutes(-1));
        var noTwin = Entry(3, "no longer in the file", Now.AddHours(-1));
        IReadOnlyList<AppItem> commands = [Item("a", null), Item("b", null), Item("c", null)];

        var rows = Order([atTwin, usedAfterNewest, noTwin]).Next(commands, last: true, newestItemUtc: Now.AddMinutes(-10));
        Assert.Equal(["#2", "a", "#1", "c", "#3"], Describe(rows));
        Assert.Equal(Now.AddDays(-1), rows[2].Time);
        Assert.Null(rows[1].Time);

        // Without the newest command's time nothing can be weighed against the commands: the entries go after them.
        Assert.Equal(["a", "#1", "c", "#2", "#3"], Describe(Order([atTwin, usedAfterNewest, noTwin]).Next(commands, last: true)));
    }

    [Fact]
    public void ARepeatedItem_ShowsOnce()
    {
        var rows = Order([]).Next([Item("x", Now), Item("y", Now.AddMinutes(-1)), Item("x", Now.AddMinutes(-2))], last: true);
        Assert.Equal(["x", "y"], Describe(rows));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void RandomLists_KeepTheRules(int seed)
    {
        var random = new Random(seed);
        for (int round = 0; round < 200; round++)
        {
            bool pinnedFirst = random.Next(2) == 0;
            bool timed = random.Next(4) != 0;
            var texts = Enumerable.Range(0, random.Next(0, 40)).Select(i => $"text {i}").ToList();
            var entries = texts.Where(_ => random.Next(3) == 0)
                .Select((t, i) => Entry(i + 1, t, Now.AddMinutes(-random.Next(0, 500)), pinned: random.Next(5) == 0))
                .ToList();
            var items = texts.Where(_ => random.Next(4) != 0)
                .Select(t => Item(t, timed ? Now.AddMinutes(-random.Next(0, 500)) : null))
                .OrderByDescending(i => i.At)
                .ToList();

            var whole = Order(entries, pinnedFirst).Next(items, last: true);
            var paged = InPages(Order(entries, pinnedFirst), items, random);
            Assert.Equal(Describe(whole), Describe(paged));

            Assert.Equal(entries.Select(e => e.Id).Order(), whole.Where(r => r.Entry is not null).Select(r => r.Entry!.Id).Order());
            var hashes = whole.Select(r => r.Entry?.ContentHash ?? r.Item!.Hash).ToList();
            Assert.Equal(hashes.Count, hashes.Distinct().Count());
            var storedHashes = entries.Select(e => e.ContentHash).ToHashSet();
            Assert.Equal(items.Where(i => !storedHashes.Contains(i.Hash)).Select(i => i.Hash), whole.Where(r => r.Item is not null).Select(r => r.Item!.Hash));
            Assert.All(whole.Where(r => r.Entry is not null), r => Assert.True(r.Time >= r.Entry!.LastUsedUtc));

            int pins = pinnedFirst ? entries.Count(e => e.IsPinned) : 0;
            Assert.All(whole.Take(pins), r => Assert.True(r.Entry?.IsPinned));
            if (timed)
            {
                var times = whole.Skip(pins).Select(r => r.Time!.Value).ToList();
                Assert.Equal(times.OrderByDescending(t => t), times);
            }
        }
    }

    private static List<MergedTabRow<AppItem>> InPages(MergedTabOrder<AppItem> order, IReadOnlyList<AppItem> items, Random random)
    {
        var rows = new List<MergedTabRow<AppItem>>();
        int at = 0;
        do
        {
            int size = random.Next(0, 8);
            var page = items.Skip(at).Take(size).ToList();
            at += page.Count;
            rows.AddRange(order.Next(page, last: at >= items.Count && random.Next(3) != 0));
        }
        while (at < items.Count);

        // A last empty page, as the panel asks for one more page when the previous one was full.
        rows.AddRange(order.Next([], last: true));
        return rows;
    }

    private static MergedTabOrder<AppItem> Order(IEnumerable<ClipEntry> stored, bool pinnedFirst = false) =>
        new(stored, pinnedFirst, i => i.Hash, i => i.At);

    private static List<string> Describe(IEnumerable<MergedTabRow<AppItem>> rows) =>
        rows.Select(r => r.Entry is { } entry ? $"#{entry.Id}" : r.Item!.Text).ToList();

    private static ClipEntry Entry(long id, string text, DateTimeOffset lastUsed, bool pinned = false) => new()
    {
        Id = id,
        Kind = ClipKind.Text,
        Preview = text,
        ContentHash = HashOf(text),
        CreatedUtc = lastUsed,
        LastUsedUtc = lastUsed,
        UseCount = 1,
        IsPinned = pinned,
        Origin = ClipOrigin.ClaudeCode,
    };

    private static AppItem Item(string text, DateTimeOffset? at) => new(text, at);

    private static string HashOf(string text) => "hash:" + text;

    public sealed record AppItem(string Text, DateTimeOffset? At)
    {
        public string Hash => HashOf(Text);
    }
}
