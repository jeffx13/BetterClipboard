using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Search;
using BetterClipboard.Core.Shells;

namespace BetterClipboard.Core.Tests;

public sealed class FuzzyMergeTests
{
    private static readonly DateTimeOffset Now = TestData.Now;

    [Fact]
    public void BestMatchesFirst_EntriesAndItemsInterleaved()
    {
        var order = Ranked(
            [Entry(1, "kept exact", 1.0, Now.AddDays(-3)), Entry(2, "kept typo", 0.85, Now), Entry(3, "pinned typo", 0.85, Now.AddDays(-10), pinned: true)]);
        var rows = order.Next(
            [Item("sent exact new", 1.0, Now.AddMinutes(-1)), Item("sent exact old", 1.0, Now.AddDays(-5)), Item("sent typo", 0.85, Now.AddHours(-1)), Item("sound", 0.5, Now)],
            last: true);

        Assert.Equal(["sent exact new", "#1", "sent exact old", "#3", "#2", "sent typo", "sound"], Describe(rows));
    }

    [Fact]
    public void ATwin_ShowsOnceAtTheBetterPlace()
    {
        var keptLongAgo = Entry(1, "continue", 0.85, Now.AddDays(-2));
        var usedLately = Entry(2, "commit", 1.0, Now.AddMinutes(-2));
        var rows = Ranked([keptLongAgo, usedLately])
            .Next([Item("continue", 0.85, Now.AddMinutes(-5)), Item("other", 0.85, Now.AddMinutes(-30)), Item("commit", 1.0, Now.AddHours(-1))], last: true);

        Assert.Equal(["#2", "#1", "other"], Describe(rows));
        Assert.Equal(Now.AddMinutes(-5), rows[1].Time);
        Assert.Same(keptLongAgo, rows[1].Entry);
    }

    [Fact]
    public void UntimedItems_KeepTheirOrderWithinAPart()
    {
        var newest = Now.AddMinutes(-10);
        var rows = Ranked([Entry(1, "kept after", 0.85, Now), Entry(2, "kept before", 0.85, Now.AddDays(-1))])
            .Next([Item("a", 1.0, null), Item("b", 0.85, null), Item("c", 1.0, null), Item("d", 0.85, null)], last: true, newest);

        Assert.Equal(["a", "c", "#1", "b", "d", "#2"], Describe(rows));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Pages_AgreeWithOneList(int seed)
    {
        var random = new Random(seed);
        double[] qualities = [1.0, 0.99, 0.85, 0.8, 0.5, 0.45];
        for (int round = 0; round < 200; round++)
        {
            var entries = Enumerable.Range(1, random.Next(0, 6))
                .Select(i => Entry(i, $"t{random.Next(12)}", qualities[random.Next(qualities.Length)], Now.AddMinutes(-random.Next(500)), pinned: random.Next(4) == 0))
                .GroupBy(e => e.ContentHash).Select(g => g.First()).ToList();
            var ranking = new SearchRanking(pinnedFirst: true);
            var items = Enumerable.Range(0, random.Next(0, 20))
                .Select(_ => Item($"t{random.Next(12)}", qualities[random.Next(qualities.Length)], Now.AddMinutes(-random.Next(500))))
                .GroupBy(i => i.Text).Select(g => g.First())
                .OrderByDescending(i => ranking.Key(i.Quality, pinned: false, i.At!.Value))
                .ToList();

            var whole = Describe(Ranked(entries).Next(items, last: true));
            var paged = Describe(InPages(Ranked(entries), items, random));
            Assert.Equal(whole, paged);
            Assert.Equal(entries.Count, whole.Count(d => d.StartsWith('#')));
            var contents = whole.Select(d => d.StartsWith('#') ? entries.Single(e => $"#{e.Id}" == d).Preview : d).ToList();
            Assert.Equal(contents.Count, contents.Distinct().Count());
        }
    }

    [Fact]
    public void ShellTab_Merge_Ranked()
    {
        var exactOld = Command("git status", Now.AddHours(-2));
        var typoNew = Command("git stauts", Now);
        var exactNew = Command("git status -s", Now.AddMinutes(-1));
        var forgotten = Command("git status --porcelain", Now);
        var quality = new Dictionary<ShellCommand, double>
        {
            [exactOld] = 1.0, [typoNew] = 0.85, [exactNew] = 1.0, [forgotten] = 1.0,
        };

        var rows = ShellTab.Merge(
            [], [typoNew, forgotten, exactNew, exactOld], [], new HashSet<string> { forgotten.Fingerprint }, pinnedFirst: true,
            ranking: new SearchRanking(pinnedFirst: true), qualityOf: c => quality[c]);

        Assert.Equal(["git status -s", "git status", "git stauts"], rows.Select(r => r.Item!.Text));
    }

    private static ShellCommand Command(string text, DateTimeOffset at) => new(ShellKind.Cmd, text, 1, at, ShellSources.CmdName);

    private static MergedTabOrder<AppItem> Ranked(IEnumerable<ClipEntry> stored) =>
        new(stored, pinnedFirst: true, i => i.Hash, i => i.At, new SearchRanking(pinnedFirst: true), i => i.Quality);

    private static List<MergedTabRow<AppItem>> InPages(MergedTabOrder<AppItem> order, IReadOnlyList<AppItem> items, Random random)
    {
        var rows = new List<MergedTabRow<AppItem>>();
        int at = 0;
        do
        {
            var page = items.Skip(at).Take(random.Next(0, 6)).ToList();
            at += page.Count;
            rows.AddRange(order.Next(page, last: false));
        }
        while (at < items.Count);

        rows.AddRange(order.Next([], last: true));
        return rows;
    }

    private static List<string> Describe(IEnumerable<MergedTabRow<AppItem>> rows) =>
        rows.Select(r => r.Entry is { } entry ? $"#{entry.Id}" : r.Item!.Text).ToList();

    private static ClipEntry Entry(long id, string text, double quality, DateTimeOffset lastUsed, bool pinned = false) => new()
    {
        Id = id,
        Kind = ClipKind.Text,
        Preview = text,
        ContentHash = "hash:" + text,
        CreatedUtc = lastUsed,
        LastUsedUtc = lastUsed,
        UseCount = 1,
        IsPinned = pinned,
        Origin = ClipOrigin.ClaudeCode,
        SearchQuality = quality,
    };

    private static AppItem Item(string text, double quality, DateTimeOffset? at) => new(text, quality, at);

    public sealed record AppItem(string Text, double Quality, DateTimeOffset? At)
    {
        public string Hash => "hash:" + Text;
    }
}
