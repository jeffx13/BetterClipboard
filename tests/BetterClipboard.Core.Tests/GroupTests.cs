using System.Globalization;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class GroupStoreTests : IDisposable
{
    private static readonly string Star = GroupIconCatalog.All[0].Glyph;
    private static readonly string Heart = GroupIconCatalog.All[1].Glyph;

    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly ClipStore store;

    public GroupStoreTests()
    {
        store = temp.OpenStore();
    }

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Groups_CreateListUpdateDelete()
    {
        var work = store.CreateGroup("  Work  ", Star, TestData.Now);
        var fun = store.CreateGroup("Fun", Heart, TestData.Now);
        Assert.Equal("Work", work.Name);
        Assert.Equal([(work.Id, "Work"), (fun.Id, "Fun")], store.GetGroups().Select(g => (g.Id, g.Name)));

        Assert.True(store.UpdateGroup(work.Id, "Office", null));
        Assert.True(store.UpdateGroup(fun.Id, null, Star));
        var groups = store.GetGroups();
        Assert.Equal(("Office", Star), (groups[0].Name, groups[0].Glyph));
        Assert.Equal(("Fun", Star), (groups[1].Name, groups[1].Glyph));
        Assert.False(store.UpdateGroup(999, "Nobody", null));

        Assert.Equal(0, store.DeleteGroup(fun.Id, TestData.Now));
        Assert.Equal([work.Id], store.GetGroups().Select(g => g.Id));

        // A deleted group's id is never reused (AUTOINCREMENT): a stale id can't hit a new group.
        Assert.True(store.CreateGroup("Next", Heart, TestData.Now).Id > fun.Id);
    }

    [Fact]
    public void Groups_ValidateNameAndGlyph()
    {
        Assert.Throws<ArgumentException>(() => store.CreateGroup("   ", Star, TestData.Now));
        Assert.Throws<ArgumentException>(() => store.CreateGroup(new string('x', ClipGroup.MaxNameLength + 1), Star, TestData.Now));
        Assert.Throws<ArgumentException>(() => store.CreateGroup("Letters", "A", TestData.Now));
        Assert.Throws<ArgumentException>(() => store.CreateGroup("Two", Star + Heart, TestData.Now));
        Assert.Throws<ArgumentException>(() => store.CreateGroup("Emoji", "😀", TestData.Now));
        var ok = store.CreateGroup(new string('x', ClipGroup.MaxNameLength), Star, TestData.Now);
        Assert.Throws<ArgumentException>(() => store.UpdateGroup(ok.Id, "", null));
        Assert.Throws<ArgumentException>(() => store.UpdateGroup(ok.Id, null, "x"));
        Assert.DoesNotContain(store.GetGroups(), g => string.IsNullOrWhiteSpace(g.Name));
    }

    /// <summary>Either would turn the direction of every text the name is set into.</summary>
    [Fact]
    public void Groups_NamesLoseDirectionControls()
    {
        // By code point, so no invisible character sits in this file.
        const char Rle = (char)0x202B, Pdf = (char)0x202C, Rlo = (char)0x202E, Lri = (char)0x2066, Pdi = (char)0x2069, Rlm = (char)0x200F;

        var star = store.CreateGroup($"{Rle}כוכב{Pdf}", Star, TestData.Now);
        Assert.Equal("כוכב", star.Name);
        Assert.True(store.UpdateGroup(star.Id, $" {Lri}Work{Pdi}{Rlo} ", null));
        Assert.Equal("Work", store.GetGroups().Single().Name);
        Assert.True(store.UpdateGroup(star.Id, $"{Rlm}בית", null));
        Assert.Equal($"{Rlm}בית", store.GetGroups().Single().Name);
        Assert.Throws<ArgumentException>(() => store.CreateGroup($"{Rle}{Pdf}", Heart, TestData.Now));
    }

    [Fact]
    public void Membership_QueryAndCounts()
    {
        var work = store.CreateGroup("Work", Star, TestData.Now);
        var fun = store.CreateGroup("Fun", Heart, TestData.Now);
        var text = Add(TestData.Text("BC-TEST quarterly report", TestData.Now.AddMinutes(-3)));
        var link = Add(TestData.Text("https://example.com/BC-TEST", TestData.Now.AddMinutes(-2)));
        var other = Add(TestData.Text("BC-TEST unrelated", TestData.Now.AddMinutes(-1)));

        Assert.True(store.AddToGroup(text.Id, work.Id, TestData.Now));
        Assert.True(store.AddToGroup(link.Id, work.Id, TestData.Now));
        Assert.True(store.AddToGroup(link.Id, fun.Id, TestData.Now));
        Assert.False(store.AddToGroup(link.Id, fun.Id, TestData.Now));
        Assert.False(store.AddToGroup(99_999, work.Id, TestData.Now));
        Assert.False(store.AddToGroup(text.Id, 99_999, TestData.Now));

        Assert.Equal([work.Id, fun.Id], store.GetEntry(link.Id)!.GroupIds);
        Assert.True(store.GetEntry(text.Id)!.IsGrouped);
        Assert.False(store.GetEntry(other.Id)!.IsGrouped);

        Assert.Equal([link.Id, text.Id], store.Query(new ClipQuery { GroupId = work.Id }).Select(e => e.Id));
        Assert.Equal([link.Id], store.Query(new ClipQuery { GroupId = work.Id, Filter = ClipFilter.Links }).Select(e => e.Id));
        Assert.Equal([text.Id], store.Query(new ClipQuery { GroupId = work.Id, SearchText = "quarterly" }).Select(e => e.Id));
        Assert.Equal([link.Id], store.Query(new ClipQuery { GroupId = fun.Id }).Select(e => e.Id));
        Assert.Equal(3, store.Query(new ClipQuery()).Count);

        Assert.Equal([2L, 1L], store.GetGroups().Select(g => g.ItemCount));
        Assert.Equal(2, store.GetStats().GroupedCount);
    }

    [Fact]
    public void Grouped_AreKeptLikePinned()
    {
        var keep = store.CreateGroup("Keep", Star, TestData.Now);
        var old = Add(TestData.Text("BC-TEST grouped and ancient", TestData.Now.AddDays(-400)));
        Add(TestData.Text("BC-TEST ungrouped and ancient", TestData.Now.AddDays(-400)));
        store.AddToGroup(old.Id, keep.Id, TestData.Now);

        Assert.Equal(1, store.Prune(new RetentionPolicy(TimeSpan.FromDays(30), 0), TestData.Now).Removed);
        Assert.Equal([old.Id], store.Query(new ClipQuery()).Select(e => e.Id));

        for (int i = 0; i < 3; i++)
        {
            Add(TestData.Text($"BC-TEST new {i}", TestData.Now.AddMinutes(i)));
        }

        // The tightest budget spares it too.
        Assert.Equal(3, store.Prune(new RetentionPolicy(null, 1), TestData.Now).Removed);
        Assert.Equal([old.Id], store.Query(new ClipQuery()).Select(e => e.Id));

        Add(TestData.Text("BC-TEST clear me", TestData.Now));
        Assert.Equal(1, store.Clear(everything: false, TestData.Now.AddMinutes(10)));
        Assert.Equal([old.Id], store.Query(new ClipQuery()).Select(e => e.Id));

        Assert.Equal(1, store.Clear(everything: true, TestData.Now.AddMinutes(11)));
        Assert.Empty(store.Query(new ClipQuery()));
        Assert.Equal(0, store.GetGroups().Single().ItemCount);
    }

    [Fact]
    public void Ungrouping_ResetsTheRetentionClockOnly()
    {
        var a = store.CreateGroup("A", Star, TestData.Now);
        var b = store.CreateGroup("B", Heart, TestData.Now);
        var ancient = Add(TestData.Text("BC-TEST ancient", TestData.Now.AddDays(-100)));
        var recent = Add(TestData.Text("BC-TEST recent", TestData.Now.AddDays(-1)));
        store.AddToGroup(ancient.Id, a.Id, TestData.Now.AddDays(-99));
        store.AddToGroup(ancient.Id, b.Id, TestData.Now.AddDays(-99));

        Assert.True(store.RemoveFromGroup(ancient.Id, a.Id, TestData.Now));
        Assert.True(store.RemoveFromGroup(ancient.Id, b.Id, TestData.Now));
        Assert.False(store.RemoveFromGroup(ancient.Id, b.Id, TestData.Now));
        Assert.Equal(TestData.Now.AddDays(-100), store.GetEntry(ancient.Id)!.LastUsedUtc);
        Assert.Equal([recent.Id, ancient.Id], store.Query(new ClipQuery()).Select(e => e.Id));

        Assert.Equal(0, store.Prune(new RetentionPolicy(TimeSpan.FromDays(30), 0), TestData.Now.AddDays(1)).Removed);
        Assert.Equal(1, store.Prune(new RetentionPolicy(null, ancient.SizeBytes), TestData.Now.AddDays(1)).Removed);
        Assert.Equal([ancient.Id], store.Query(new ClipQuery()).Select(e => e.Id));

        // The fresh clock runs out like any other: 31 days after the ungrouping, the age limit applies again.
        Assert.Equal(1, store.Prune(new RetentionPolicy(TimeSpan.FromDays(30), 0), TestData.Now.AddDays(31)).Removed);
    }

    [Fact]
    public void Unpinning_ResetsTheRetentionClockLikeUngrouping()
    {
        var pinned = Add(TestData.Text("BC-TEST pinned long ago", TestData.Now.AddDays(-100)));
        var never = Add(TestData.Text("BC-TEST never pinned", TestData.Now.AddDays(-101)));
        var recent = Add(TestData.Text("BC-TEST recent", TestData.Now.AddDays(-1)));
        Assert.True(store.SetPinned(pinned.Id, true, TestData.Now.AddDays(-99)));

        Assert.True(store.SetPinned(pinned.Id, false, TestData.Now));
        Assert.True(store.SetPinned(never.Id, false, TestData.Now));
        Assert.False(store.GetEntry(pinned.Id)!.IsPinned);
        Assert.Equal(TestData.Now.AddDays(-100), store.GetEntry(pinned.Id)!.LastUsedUtc);
        Assert.Equal([recent.Id, pinned.Id, never.Id], store.Query(new ClipQuery()).Select(e => e.Id));

        // A day later a 30-day limit takes the entry that was never pinned and keeps the one unpinned a day ago.
        Assert.Equal(1, store.Prune(new RetentionPolicy(TimeSpan.FromDays(30), 0), TestData.Now.AddDays(1)).Removed);
        Assert.Equal([recent.Id, pinned.Id], store.Query(new ClipQuery()).Select(e => e.Id));
        Assert.Equal(1, store.Prune(new RetentionPolicy(null, pinned.SizeBytes), TestData.Now.AddDays(1)).Removed);
        Assert.Equal([pinned.Id], store.Query(new ClipQuery()).Select(e => e.Id));

        // The fresh clock runs out like any other: 31 days after the unpin, the age limit applies again.
        Assert.Equal(1, store.Prune(new RetentionPolicy(TimeSpan.FromDays(30), 0), TestData.Now.AddDays(31)).Removed);
    }

    [Fact]
    public void DeletingAGroup_KeepsItemsAndResetsOnlyTheUnprotected()
    {
        var doomed = store.CreateGroup("Doomed", Star, TestData.Now);
        var stays = store.CreateGroup("Stays", Heart, TestData.Now);
        var both = Add(TestData.Text("BC-TEST in both", TestData.Now.AddDays(-100)));
        var only = Add(TestData.Text("BC-TEST only doomed", TestData.Now.AddDays(-100)));
        store.AddToGroup(both.Id, doomed.Id, TestData.Now);
        store.AddToGroup(both.Id, stays.Id, TestData.Now);
        store.AddToGroup(only.Id, doomed.Id, TestData.Now);

        Assert.Equal(2, store.DeleteGroup(doomed.Id, TestData.Now));
        Assert.Equal([stays.Id], store.GetEntry(both.Id)!.GroupIds);
        Assert.Empty(store.GetEntry(only.Id)!.GroupIds);

        // The reset clock protects "only" from the 30-day limit today, but no longer from a clear.
        Assert.Equal(0, store.Prune(new RetentionPolicy(TimeSpan.FromDays(30), 0), TestData.Now).Removed);
        Assert.Equal(1, store.Clear(everything: false, TestData.Now.AddMinutes(1)));
        Assert.Equal([both.Id], store.Query(new ClipQuery()).Select(e => e.Id));
    }

    [Fact]
    public void DeletingAnEntry_RemovesItsMemberships()
    {
        var group = store.CreateGroup("G", Star, TestData.Now);
        var entry = Add(TestData.Text("BC-TEST member"));
        store.AddToGroup(entry.Id, group.Id, TestData.Now);
        Assert.True(store.Delete(entry.Id, TestData.Now));
        Assert.Equal(0, store.GetGroups().Single().ItemCount);
        Assert.Equal(0, store.GetStats().GroupedCount);
    }

    private ClipEntry Add(ClipCapture capture) =>
        store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: true)!.Entry;
}

public sealed class GroupServiceTests : IAsyncLifetime
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly List<ClipChangedEventArgs> changes = [];
    private int groupEvents;
    private ClipHistoryService service = null!;

    public ValueTask InitializeAsync()
    {
        var store = temp.OpenStore();
        service = new ClipHistoryService(store, null, () => new CaptureRules { Retention = RetentionPolicy.Unlimited });
        service.Changed += (_, e) =>
        {
            lock (changes)
            {
                changes.Add(e);
            }
        };
        service.GroupsChanged += (_, _) => Interlocked.Increment(ref groupEvents);
        service.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await service.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public async Task GroupOperations_AreAnnounced()
    {
        var entry = (await service.AddAsync(TestData.Text("BC-TEST card")))!;
        var group = await service.CreateGroupAsync("Work", GroupIconCatalog.Default.Glyph);
        Assert.Equal(1, groupEvents);

        changes.Clear();
        Assert.Equal(1, await service.AddToGroupAsync([entry.Id, entry.Id, 424242], group.Id));
        Assert.Equal(2, groupEvents);
        var updated = Assert.Single(Snapshot());
        Assert.Equal(ClipChangeKind.Updated, updated.Kind);
        Assert.Equal([group.Id], updated.Entry!.GroupIds);
        Assert.Equal(0, await service.AddToGroupAsync([entry.Id], group.Id));

        Assert.True(await service.UpdateGroupAsync(group.Id, "Office", null));
        Assert.Equal("Office", (await service.GetGroupsAsync()).Single().Name);

        changes.Clear();
        Assert.True(await service.RemoveFromGroupAsync(entry.Id, group.Id));
        Assert.Empty(Assert.Single(Snapshot()).Entry!.GroupIds);

        await service.AddToGroupAsync([entry.Id], group.Id);
        changes.Clear();
        Assert.Equal(1, await service.DeleteGroupAsync(group.Id));
        Assert.Equal(ClipChangeKind.Reset, Assert.Single(Snapshot()).Kind);
        Assert.Empty(await service.GetGroupsAsync());
        await Assert.ThrowsAsync<ArgumentException>(() => service.CreateGroupAsync("Bad", "B"));
    }

    private List<ClipChangedEventArgs> Snapshot()
    {
        lock (changes)
        {
            return [.. changes];
        }
    }
}

