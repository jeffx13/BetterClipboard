using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class HistoryBudgetTests : IDisposable
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly List<HistoryBudgetWarning> warnings = [];
    private readonly ClipStore store;
    private long limit;

    public HistoryBudgetTests()
    {
        store = temp.OpenStore();
    }

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Warnings_ComeOnceUntilThereIsRoomAgain()
    {
        var policy = new HistoryBudgetWarnings(null);
        bool? Use(long perMille, bool removed = false) => policy.Check(perMille, 1000, removed)?.IsFull;

        Assert.Null(Use(899));
        Assert.False(Use(900));
        Assert.Null(Use(990));
        Assert.True(Use(995));

        // Removing the oldest entries leaves a full history a little below its limit.
        Assert.Null(Use(960, removed: true));
        Assert.Null(Use(890));
        Assert.Null(Use(1000));

        Assert.Null(Use(879));
        Assert.True(Use(700, removed: true));
        Assert.Null(Use(100));
        Assert.False(Use(950));
    }

    [Fact]
    public void Warnings_ANewLimitStartsOver()
    {
        var policy = new HistoryBudgetWarnings("100@1000");
        Assert.Null(policy.Check(1000, 1100, removedForSize: false));
        Assert.Equal("90@1100", policy.State);
        Assert.True(policy.Check(1100, 1100, removedForSize: false)!.IsFull);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("no level")]
    [InlineData("90")]
    [InlineData("-1@1000")]
    public void Warnings_StartOverWithoutAReadableState(string? state) =>
        Assert.False(new HistoryBudgetWarnings(state).Check(900, 1000, removedForSize: false)!.IsFull);

    [Fact]
    public void RetentionStats_CountWhatTheLimitsCount()
    {
        var empty = store.GetRetentionStats();
        Assert.Equal(new RetentionStats(0, 0, 0, 0, 0, empty.DatabaseBytes), empty);
        Assert.True(empty.DatabaseBytes > 0);

        var oldest = Add("oldest", 300, -50);
        var newest = Add("newest", 100, -30);
        var pinned = Add("pinned", 900, -60);
        var grouped = Add("grouped", 800, -70);
        store.SetPinned(pinned.Id, true, TestData.Now);
        store.AddToGroup(grouped.Id, store.CreateGroup("Work", GroupIconCatalog.All[0].Glyph, TestData.Now).Id, TestData.Now);

        var stats = store.GetRetentionStats();
        Assert.Equal(
            new RetentionStats(2, oldest.SizeBytes + newest.SizeBytes, 2, pinned.SizeBytes + grouped.SizeBytes, pinned.SizeBytes, stats.DatabaseBytes),
            stats);
    }

    [Fact]
    public void Prune_TakesPicturesAndFilesBeforeText()
    {
        var oldText = Add("old text", 300, -90);
        var newText = Add("new text", 300, -10);
        var picture = Add(TestData.Image(1, 500));
        var files = Add(TestData.Files(@"C:\report.txt"));
        var pinnedPicture = Add(TestData.Image(2, 900));
        var latest = Add("latest", 10, 1);
        store.SetPinned(pinnedPicture.Id, true, TestData.Now);

        PruneTo(oldText, newText, files, latest);
        PruneTo(oldText, newText, latest);
        PruneTo(newText, latest);

        void PruneTo(params ClipEntry[] staying)
        {
            Assert.Equal(1, store.Prune(new RetentionPolicy(null, staying.Sum(entry => entry.SizeBytes)), TestData.Now).RemovedForSize);
            Assert.Equal(staying.Append(pinnedPicture).Select(entry => entry.Id).Order(), Ids().Order());
        }
    }

    [Fact]
    public void Prune_TakesTheNewestEntryLast()
    {
        Add("older", 300, -60);
        Add("old", 300, -50);
        var picture = Add(TestData.Image(1, 500));

        Assert.Equal(new PruneResult(2, 2, picture.SizeBytes), store.Prune(new RetentionPolicy(null, picture.SizeBytes), TestData.Now));
        Assert.Equal([picture.Id], Ids());
        Assert.Equal(new PruneResult(1, 1, 0), store.Prune(new RetentionPolicy(null, picture.SizeBytes - 1), TestData.Now));
    }

    [Fact]
    public void Prune_DoesNotCountWhatTheUserJustDeleted()
    {
        var (old, large, latest) = (Add("old", 100, -60), Add("large", 900, -30), Add("latest", 100, 0));
        var policy = new RetentionPolicy(null, old.SizeBytes + latest.SizeBytes);
        store.DeleteLater([large.Id], batch: 1);
        Assert.Equal(new PruneResult(0, 0, policy.MaxTotalBytes), store.Prune(policy, TestData.Now));

        store.BringBack(batch: 1);
        Assert.Equal(1, store.Prune(policy, TestData.Now).Removed);
        Assert.Equal([old.Id, latest.Id], Ids().Order());
    }

    [Fact]
    public void Prune_OfOneLargerThanTheLimit_TakesOnlyThatOne()
    {
        var old = Add("old", 100, -60);
        var picture = Add(TestData.Image(1, 100));
        var large = Add("large", 900, -10);
        Assert.Equal(new PruneResult(1, 1, old.SizeBytes + picture.SizeBytes), store.Prune(new RetentionPolicy(null, large.SizeBytes - 1), TestData.Now));
        Assert.Equal([old.Id, picture.Id], Ids().Order());
        Assert.Equal(256L * 1024 * 1024, CaptureRules.FromSettings(new AppSettings { MaxTotalSizeMB = 256 }).MaxItemBytes);
        Assert.Equal(CaptureRules.LargestItem, CaptureRules.FromSettings(new AppSettings { MaxTotalSizeMB = 0 }).MaxItemBytes);
    }

    [Fact]
    public void Prune_TellsWhatItRemovedAndWhatCountsNow()
    {
        var oldest = Add("oldest", 300, -50);
        var middle = Add("middle", 300, -40);
        var newest = Add("newest", 300, -30);
        store.SetPinned(Add("pinned", 900, -60).Id, true, TestData.Now);
        long all = oldest.SizeBytes + middle.SizeBytes + newest.SizeBytes;

        Assert.Equal(new PruneResult(0, 0, null), store.Prune(new RetentionPolicy(null, 0), TestData.Now));
        Assert.Equal(new PruneResult(0, 0, all), store.Prune(new RetentionPolicy(null, all), TestData.Now));

        var tooMuch = new RetentionPolicy(null, all - 1);
        Assert.Equal(1, store.Prune(tooMuch, TestData.Now, onlyCount: true).Removed);
        Assert.Contains(oldest.Id, Ids());
        Assert.Equal(new PruneResult(1, 1, middle.SizeBytes + newest.SizeBytes), store.Prune(tooMuch, TestData.Now));
        Assert.DoesNotContain(oldest.Id, Ids());

        Assert.Equal(new PruneResult(1, 0, newest.SizeBytes), store.Prune(new RetentionPolicy(TimeSpan.FromMinutes(35), all), TestData.Now));
    }

    [Fact]
    public void Query_LargestFirst()
    {
        var small = Add("small", 10, -10);
        var large = Add("large", 900, -50);
        var mediumOld = Add("medium old", 400, -40);
        var mediumNew = Add("medium new", 400, -20);

        Assert.Equal([large.Id, mediumNew.Id, mediumOld.Id, small.Id], Ids(new ClipQuery { LargestFirst = true }));
        Assert.Equal([mediumNew.Id, mediumOld.Id], Ids(new ClipQuery { LargestFirst = true, Offset = 1, Limit = 2 }));
        Assert.Equal([mediumNew.Id, mediumOld.Id], Ids(new ClipQuery { LargestFirst = true, SearchText = "medium" }));
    }

    [Fact]
    public void DeleteMany_KeepsImportsFromBringingThemBack()
    {
        var a = Add("first", 50, -10);
        var b = Add("second", 50, -9);
        var keep = Add("kept", 50, -8);

        Assert.Empty(store.DeleteMany([], TestData.Now));
        Assert.Equal([a.Id, b.Id], store.DeleteMany([a.Id, 987_654, b.Id, a.Id], TestData.Now));
        Assert.Equal([keep.Id], Ids());

        var import = TestData.Text("first" + new string('x', 50), TestData.Now.AddMinutes(1), ClipOrigin.WindowsHistory);
        Assert.Null(store.Upsert(import, ContentClassifier.Classify(import)!, null, bumpIfExists: false));
    }

    [Fact]
    public async Task Service_WarnsTwice_AlsoAcrossARestart()
    {
        await using (var service = Start())
        {
            limit = (await service.AddAsync(Copy(0)))!.SizeBytes * 20;
            for (int i = 1; i < 22; i++)
            {
                await service.AddAsync(Copy(i));
            }

            Assert.Equal(20, store.GetRetentionStats().CountedItems);
            Assert.Equal([new(IsFull: false, limit), new HistoryBudgetWarning(IsFull: true, limit)], warnings);
        }

        warnings.Clear();
        await using (var service = Start())
        {
            await service.AddAsync(Copy(22));
            Assert.Empty(warnings);

            Assert.Equal(10, (await service.DeleteAsync([.. Ids().Skip(10)])).Count);
            await service.AddAsync(Copy(23));
            for (int i = 24; i < 32; i++)
            {
                await service.AddAsync(Copy(i));
            }

            Assert.False(Assert.Single(warnings).IsFull);
        }
    }

    [Fact]
    public async Task Service_AListenerThatFails_NeverFailsTheCopy()
    {
        await using var service = Start();
        service.BudgetWarning += (_, _) => throw new InvalidOperationException("listener");
        service.Changed += (_, _) => throw new InvalidOperationException("listener");
        limit = (await service.AddAsync(Copy(0)))!.SizeBytes;
        Assert.NotNull(await service.AddAsync(Copy(1)));
        Assert.Equal(1, store.GetRetentionStats().CountedItems);
    }

    private ClipHistoryService Start()
    {
        var service = new ClipHistoryService(store, null, () => new CaptureRules { Retention = new RetentionPolicy(null, limit) });
        service.BudgetWarning += (_, warning) => warnings.Add(warning);
        service.Start();
        return service;
    }

    private static ClipCapture Copy(int number) => TestData.Text($"copy {number:000}", TestData.Now.AddSeconds(number));

    private ClipEntry Add(string start, int length, int minutes) => Add(TestData.Text(start + new string('x', length), TestData.Now.AddMinutes(minutes)));

    private ClipEntry Add(ClipCapture capture) => store.Upsert(capture, ContentClassifier.Classify(capture)!, null, bumpIfExists: true)!.Entry;

    private IEnumerable<long> Ids(ClipQuery? query = null) => store.Query(query ?? new ClipQuery { Limit = 1000 }, TestContext.Current.CancellationToken).Select(entry => entry.Id);
}
