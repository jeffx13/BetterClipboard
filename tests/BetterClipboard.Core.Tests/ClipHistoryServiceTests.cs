using BetterClipboard.Core.Content;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class ClipHistoryServiceTests : IAsyncLifetime
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly List<ClipChangedEventArgs> events = [];
    private CaptureRules rules = new() { Retention = RetentionPolicy.Unlimited };
    private ClipHistoryService service = null!;
    private FakeImageAnalyzer analyzer = null!;

    public ValueTask InitializeAsync()
    {
        var store = temp.OpenStore();
        analyzer = new FakeImageAnalyzer();
        service = new ClipHistoryService(store, analyzer, () => rules);
        service.Changed += (_, e) =>
        {
            lock (events)
            {
                events.Add(e);
            }
        };
        service.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await service.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public async Task Capture_AddsThenUpdates()
    {
        var first = await service.AddAsync(TestData.Text("hello"));
        var second = await service.AddAsync(TestData.Text("hello", TestData.Now.AddMinutes(1)));
        Assert.NotNull(first);
        Assert.Equal(first!.Id, second!.Id);
        Assert.Equal([ClipChangeKind.Added, ClipChangeKind.Updated], Kinds());
    }

    [Fact]
    public async Task Pause_DropsLiveCapturesOnly()
    {
        rules = rules with { IsPaused = true };
        Assert.Null(await service.AddAsync(TestData.Text("live")));
        Assert.NotNull(await service.AddAsync(TestData.Text("import", origin: ClipOrigin.WindowsHistory)));
    }

    [Fact]
    public async Task ShareXShots_ObeyPauseIgnoreAndBump()
    {
        rules = rules with { IsPaused = true };
        Assert.Null(await service.AddAsync(TestData.ShareXShot(1)));

        rules = rules with { IsPaused = false, IgnoredProcessNames = new HashSet<string>(["ShareX"], StringComparer.OrdinalIgnoreCase) };
        Assert.Null(await service.AddAsync(TestData.ShareXShot(1)));

        rules = rules with { IgnoredProcessNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) };
        var shot = await service.AddAsync(TestData.ShareXShot(1, TestData.Now.AddMinutes(-5)));
        await service.AddAsync(TestData.Text("newer text", TestData.Now.AddMinutes(-1)));
        var again = await service.AddAsync(TestData.ShareXShot(1, TestData.Now));
        Assert.Equal(shot!.Id, again!.Id);
        Assert.Equal(shot.Id, (await service.QueryAsync(new ClipQuery { PinnedFirst = false }, TestContext.Current.CancellationToken))[0].Id);
    }

    [Fact]
    public async Task StateValues_RoundTripThroughTheWorker()
    {
        Assert.Null(await service.GetStateValueAsync("sharex.last_seen_utc"));
        await service.SetStateValueAsync("sharex.last_seen_utc", "marker");
        Assert.Equal("marker", await service.GetStateValueAsync("sharex.last_seen_utc"));
    }

    [Fact]
    public async Task IgnoredApps_AreSkipped()
    {
        rules = rules with { IgnoredProcessNames = new HashSet<string>(["keepass"], StringComparer.OrdinalIgnoreCase) };
        var keepass = new SourceAppInfo("KeePass", @"C:\KeePass\KeePass.exe", "KeePass");
        Assert.Null(await service.AddAsync(TestData.Text("hunter2", source: keepass)));
        Assert.NotNull(await service.AddAsync(TestData.Text("fine")));
    }

    [Fact]
    public async Task WhitespaceOnlyCopies_AreNotKept()
    {
        Assert.Null(await service.AddAsync(TestData.Text(" ")));
        Assert.Null(await service.AddAsync(TestData.Text("\r\n\t ")));
        Assert.Null(await service.AddAsync(TestData.Text(" ", origin: ClipOrigin.WindowsHistory)));
        Assert.Null(await service.AddAsync(TestData.Text("\u00A0", origin: ClipOrigin.WindowsPinned, pin: true)));
        Assert.Null(await service.AddAsync(TestData.Rich("\n", "<p></p>")));
        Assert.Empty(Kinds());

        Assert.NotNull(await service.AddAsync(TestData.Text(" kept ")));
        var picture = new ClipCapture
        {
            Formats =
            [
                new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(" ")),
                new ClipFormatData(ClipFormatNames.Png, [9, 9, 9, 9]),
            ],
            CapturedAtUtc = TestData.Now,
            Source = TestData.Notepad,
        };
        Assert.NotNull(await service.AddAsync(picture));
        Assert.Equal(2, (await service.QueryAsync(new ClipQuery(), TestContext.Current.CancellationToken)).Count);
    }

    [Fact]
    public async Task SizeLimit_IsEnforced()
    {
        rules = rules with { MaxItemBytes = 10 };
        Assert.Null(await service.AddAsync(TestData.Text("this is more than ten bytes")));
    }

    [Fact]
    public async Task KindSwitches_AreHonored()
    {
        rules = rules with { CaptureImages = false, CaptureFiles = false };
        Assert.Null(await service.AddAsync(TestData.Image(1)));
        Assert.Null(await service.AddAsync(TestData.Files(@"C:\x.txt")));

        // What is left of a picture copied in a browser.
        var markup = new ClipFormatData(ClipFormatNames.Html, "<img src='a.png'>"u8.ToArray());
        Assert.Null(await service.AddAsync(new ClipCapture { Formats = [markup] }));
    }

    [Fact]
    public async Task WhatTheUserKeeps_IsStoredWhateverIsRecorded()
    {
        rules = rules with { IsPaused = true, CaptureFiles = false, IgnoredProcessNames = new HashSet<string> { "Notepad" } };
        var files = TestData.Files(@"C:\x.txt");
        Assert.Null(await service.AddAsync(files));
        var kept = await service.AddAsync(new ClipCapture { Formats = files.Formats, Source = files.Source, Pin = true, IsKept = true });
        Assert.True(kept!.IsPinned);
    }

    [Fact]
    public async Task UsedWithoutMoving_CountsAndStaysYoung()
    {
        var old = await service.AddAsync(TestData.Text("daily", DateTimeOffset.UtcNow.AddDays(-40)));
        await service.AddAsync(TestData.Text("never used", DateTimeOffset.UtcNow.AddDays(-40)));
        await service.MarkUsedAsync(old!.Id, toTop: false);
        rules = rules with { Retention = RetentionPolicy.From(30, 0) };
        await service.PruneAsync();
        var left = (await service.QueryAsync(new ClipQuery(), TestContext.Current.CancellationToken)).Single();
        Assert.Equal((old.Id, 2, old.LastUsedUtc), (left.Id, left.UseCount, left.LastUsedUtc));
    }

    [Fact]
    public async Task Images_AreAnalyzed()
    {
        var entry = await service.AddAsync(TestData.Image(5));
        Assert.Equal(1, analyzer.Calls);
        Assert.Equal(640, entry!.ImageWidth);
        Assert.True(entry.HasThumbnail);
    }

    [Fact]
    public async Task Images_DedupeByPixels()
    {
        analyzer.PixelHash = "same-pixels";
        var first = await service.AddAsync(TestData.Image(1));
        var second = await service.AddAsync(TestData.Image(2));
        Assert.Equal(first!.Id, second!.Id);
        Assert.Equal(2, second.UseCount);
    }

    [Fact]
    public async Task AnalyzerFailure_StillStoresImage()
    {
        analyzer.Throw = true;
        var entry = await service.AddAsync(TestData.Image(6));
        Assert.NotNull(entry);
        Assert.False(entry!.HasThumbnail);
    }

    [Fact]
    public async Task Import_RaisesSingleReset()
    {
        await service.AddAsync(TestData.Text("already here"));
        events.Clear();
        int created = await service.ImportAsync(
        [
            TestData.Text("already here", origin: ClipOrigin.WindowsHistory),
            TestData.Text("from windows", origin: ClipOrigin.WindowsHistory),
            TestData.Text("pinned in windows", origin: ClipOrigin.WindowsPinned, pin: true),
        ]);
        Assert.Equal(2, created);
        Assert.Equal([ClipChangeKind.Reset], Kinds());
        var pinned = await service.QueryAsync(new ClipQuery { Filter = ClipFilter.Pinned }, TestContext.Current.CancellationToken);
        Assert.Equal("pinned in windows", pinned.Single().Preview);
    }

    [Fact]
    public async Task Mutations_AreSerializedAndAnnounced()
    {
        var entry = (await service.AddAsync(TestData.Text("mutate me")))!;
        await service.SetPinnedAsync(entry.Id, true);
        await service.MarkUsedAsync(entry.Id);
        await service.DeleteAsync([entry.Id]);
        Assert.Equal([ClipChangeKind.Added, ClipChangeKind.Updated, ClipChangeKind.Updated, ClipChangeKind.Removed], Kinds());
        Assert.Empty(await service.QueryAsync(new ClipQuery(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Retention_AppliesOnCapture()
    {
        var first = (await service.AddAsync(TestData.Text("t0", TestData.Now)))!;
        rules = rules with { Retention = new RetentionPolicy(null, first.SizeBytes * 2) };
        for (int i = 1; i < 4; i++)
        {
            await service.AddAsync(TestData.Text($"t{i}", TestData.Now.AddMinutes(i)));
        }

        Assert.Equal(["t3", "t2"], (await service.QueryAsync(new ClipQuery(), TestContext.Current.CancellationToken)).Select(e => e.Preview));
    }

    /// <summary>The app's exit relies on the first half: it queues the draft of an open editor, then disposes the history.</summary>
    [Fact]
    public async Task StateWrite_QueuedBeforeDispose_IsWritten_OneAfterIsRefused()
    {
        // Not awaited before the dispose: the exit queues the draft and goes on stopping the app.
        var queued = service.SetStateValueAsync(EditDrafts.StateName, "BC-TEST draft");
        await service.DisposeAsync();
        await queued;

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.SetStateValueAsync(EditDrafts.StateName, "BC-TEST late"));

        var reopened = temp.OpenStore();
        Assert.Equal("BC-TEST draft", reopened.GetStateValue(EditDrafts.StateName));
    }

    [Fact]
    public async Task AfterDispose_OperationsFail()
    {
        await service.DisposeAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.AddAsync(TestData.Text("late")));
    }

    private List<ClipChangeKind> Kinds()
    {
        lock (events)
        {
            return events.Select(e => e.Kind).ToList();
        }
    }

    private sealed class FakeImageAnalyzer : IImageAnalyzer
    {
        public int Calls { get; private set; }

        public bool Throw { get; set; }

        public string? PixelHash { get; set; }

        public Task<ImageAnalysis?> AnalyzeAsync(ClipCapture capture, CancellationToken cancellationToken)
        {
            Calls++;
            if (Throw)
            {
                throw new InvalidDataException("corrupt bitmap");
            }

            return Task.FromResult<ImageAnalysis?>(new ImageAnalysis(640, 480, [0x89, 0x50], PixelHash));
        }
    }
}
