using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class ScreenshotRecyclingTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Written = new(2026, 11, 20, 8, 30, 15, 123, TimeSpan.Zero);

    private readonly TempDirectory temp = TestData.NewTempDirectory();
    private readonly FakeRecycler recycler = new();
    private ClipStore store = null!;
    private ClipHistoryService service = null!;

    public ValueTask InitializeAsync()
    {
        store = new ClipStore(temp.DatabasePath);
        store.Initialize();
        service = new ClipHistoryService(store, null, () => new CaptureRules { Retention = RetentionPolicy.Unlimited }) { FileRecycler = recycler };
        service.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await service.DisposeAsync();
        temp.Dispose();
    }

    [Theory]
    [InlineData(ClipOrigin.WindowsScreenshot, 0)]
    [InlineData(ClipOrigin.ShareX, 1234)]
    public async Task Delete_RecyclesTheImportedUnchangedFile(ClipOrigin origin, long extraTicks)
    {
        recycler.Has(@"C:\Shots\a.png", modified: Written.AddTicks(extraTicks));
        var entry = await AddAsync(1, origin, "a", onDisk: false);
        var reports = new List<RecycleResult>();
        service.ScreenshotsRecycled += (_, result) => reports.Add(result);

        await service.DeleteAsync(entry.Id);

        Assert.Equal([@"C:\Shots\a.png"], recycler.Recycled);
        Assert.Equal(new RecycleResult(1, 0), Assert.Single(reports));
        Assert.Null(await service.GetEntryAsync(entry.Id));
    }

    [Theory]
    [InlineData(ClipOrigin.Captured, 1000, 0)]
    [InlineData(ClipOrigin.ShareX, -1, 0)]
    [InlineData(ClipOrigin.ShareX, 5000, 0)]
    [InlineData(ClipOrigin.ShareX, 1000, 5)]
    public async Task Delete_LeavesEveryOtherFileAlone(ClipOrigin origin, long sizeOnDisk, int minutesLater)
    {
        if (sizeOnDisk >= 0)
        {
            recycler.Has(@"C:\Shots\a.png", sizeOnDisk, Written.AddMinutes(minutesLater));
        }

        var entry = await AddAsync(1, origin, "a", onDisk: false);

        await service.DeleteAsync(entry.Id);

        Assert.Empty(recycler.Recycled);
        Assert.Null(await service.GetEntryAsync(entry.Id));
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData(1000L, false)]
    public async Task Delete_LeavesAFileWhoseSizeOrTimeWasNotRecorded(long? size, bool dated)
    {
        var file = new SourceFile(@"C:\Shots\a.png", size, Written, dated ? Written : null, "PNG");
        var entry = await AddAsync(1, ClipOrigin.ShareX, "a", file: file);

        await service.DeleteAsync(entry.Id);

        Assert.Empty(recycler.Recycled);
    }

    [Fact]
    public async Task Delete_WithoutARecyclerLeavesTheFile()
    {
        service.FileRecycler = null;
        var entry = await AddAsync(1, ClipOrigin.ShareX, "a");

        await service.DeleteAsync(entry.Id);

        Assert.Empty(recycler.Recycled);
        Assert.Null(await service.GetEntryAsync(entry.Id));
    }

    [Fact]
    public async Task Delete_WaitsForTheLastCardThatUsesTheFile()
    {
        var first = await AddAsync(1, ClipOrigin.ShareX, "a");
        var second = await AddAsync(2, ClipOrigin.ShareX, "a");

        await service.DeleteAsync(first.Id);
        Assert.Empty(recycler.Recycled);

        await service.DeleteAsync(second.Id);
        Assert.Equal([@"C:\Shots\a.png"], recycler.Recycled);
    }

    [Fact]
    public async Task BclipDeleteAndForget_NeverRecycleFiles()
    {
        var a = await AddAsync(1, ClipOrigin.WindowsScreenshot, "a");
        var b = await AddAsync(2, ClipOrigin.ShareX, "b");
        var processor = new CliCommandProcessor(service, new NoClipboard(), new NoExporter(), () => new AppSettings(), () => new CliCaptureStats(0, 0, 0, 0, 0, 0, 0), "9.9.9");

        Assert.True((await processor.ExecuteAsync(new CliRequest { Command = CliCommands.Delete, Id = a.Id }, CancellationToken.None)).Ok);
        Assert.True((await processor.ExecuteAsync(new CliRequest { Command = CliCommands.Forget, Id = b.Id }, CancellationToken.None)).Ok);

        Assert.Empty(recycler.Recycled);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Delete_AFailureIsReportedAndTheCardIsGoneAnyway(bool shellThrows)
    {
        recycler.Fail = !shellThrows;
        recycler.Throw = shellThrows;
        var entry = await AddAsync(1, ClipOrigin.ShareX, "a");
        var reports = new List<RecycleResult>();
        service.ScreenshotsRecycled += (_, result) => reports.Add(result);

        await service.DeleteAsync(entry.Id);

        Assert.Null(await service.GetEntryAsync(entry.Id));
        Assert.Equal(shellThrows ? 0 : 1, reports.Count);
        Assert.All(reports, report => Assert.Equal(new RecycleResult(0, 1), report));
    }

    [Fact]
    public async Task Forget_RecyclesTheFile()
    {
        var entry = await AddAsync(1, ClipOrigin.ShareX, "a");

        Assert.Equal([entry.Id], (await service.ForgetAsync(entry.Id))!.RemovedIds);
        Assert.Equal([@"C:\Shots\a.png"], recycler.Recycled);
    }

    [Fact]
    public async Task Clear_RecyclesWhatItDeletesAndCountsItFirst()
    {
        await AddAsync(1, ClipOrigin.ShareX, "plain");
        await service.SetPinnedAsync((await AddAsync(2, ClipOrigin.ShareX, "kept")).Id, true);
        await AddAsync(3, ClipOrigin.WindowsScreenshot, "shared");
        await service.SetPinnedAsync((await AddAsync(4, ClipOrigin.ShareX, "shared")).Id, true);
        await AddAsync(5, ClipOrigin.ShareX, "missing", onDisk: false);
        await AddAsync(6, ClipOrigin.Captured, "copy");

        Assert.Equal(1, await service.CountScreenshotFilesAsync(includePinned: false));
        Assert.Equal(3, await service.CountScreenshotFilesAsync(includePinned: true));
        Assert.Empty(recycler.Recycled);

        Assert.Equal(4, await service.ClearAsync(includePinned: false));
        Assert.Equal([@"C:\Shots\plain.png"], recycler.Recycled);

        Assert.Equal(2, await service.ClearAsync(includePinned: true));
        Assert.Equal([@"C:\Shots\kept.png", @"C:\Shots\plain.png", @"C:\Shots\shared.png"], recycler.Recycled.Order());
    }

    [Fact]
    public async Task DeleteListed_OneOperationWithItsCounts()
    {
        recycler.FailPath = @"C:\Shots\c.png";
        var one = await AddAsync(1, ClipOrigin.ShareX, "a");
        var two = await AddAsync(2, ClipOrigin.WindowsScreenshot, "b");
        var three = await AddAsync(3, ClipOrigin.ShareX, "c");
        var text = (await service.AddAsync(TestData.Text("a text card")))!;
        var kept = (await service.AddAsync(TestData.Text("kept by the caller")))!;
        var events = new List<ClipChangeKind>();
        service.Changed += (_, e) => events.Add(e.Kind);

        var result = await service.DeleteListedAsync([one.Id, two.Id, three.Id, text.Id, 9999, one.Id]);

        Assert.Equal(new ListedDeletion(4, 2, 1), result);
        Assert.Equal([ClipChangeKind.Reset], events);
        Assert.Equal([@"C:\Shots\a.png", @"C:\Shots\b.png"], recycler.Recycled.Order());
        Assert.NotNull(await service.GetEntryAsync(kept.Id));
        Assert.Equal(new ListedDeletion(0, 0, 0), await service.DeleteListedAsync([]));
    }

    [Fact]
    public async Task Pruning_NeverRecycles()
    {
        await AddAsync(1, ClipOrigin.ShareX, "old");
        await AddAsync(2, ClipOrigin.ShareX, "newer");

        await using var pruning = new ClipHistoryService(store, null, () => new CaptureRules { Retention = new RetentionPolicy(1, null, 0) }) { FileRecycler = recycler };
        pruning.Start();
        Assert.Equal(1, await pruning.PruneAsync());

        Assert.Empty(recycler.Recycled);
        Assert.Single(await service.QueryAsync(new ClipQuery(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeleteListed_TakesMoreThanAPageOfCards()
    {
        var ids = new List<long>();
        for (int i = 0; i < 130; i++)
        {
            ids.Add((await service.AddAsync(TestData.Text($"listed card {i:000}", at: TestData.Now.AddSeconds(i))))!.Id);
        }

        var other = (await service.AddAsync(TestData.Text("another card")))!;

        Assert.Equal(130, (await service.DeleteListedAsync(ids)).Deleted);
        Assert.Equal([other.Id], (await service.QueryAsync(new ClipQuery { Limit = 500 })).Select(entry => entry.Id));
    }

    [Fact]
    public void DeleteListed_SelectsEveryUnpinnedCardOnce()
    {
        ClipEntry[] listed = [Card(1, pinned: true), Card(2), Card(3), Card(3), Card(4, pinned: true)];

        Assert.Equal([2L, 3L], DeleteListed.Select(listed));
        Assert.Empty(DeleteListed.Select(listed.Where(entry => entry.IsPinned)));
    }

    [Theory]
    [InlineData(214, 37, 0, "Deleted 214 cards, 37 screenshots moved to the Recycle Bin")]
    [InlineData(1, 0, 0, "Deleted 1 card")]
    [InlineData(5, 2, 1, "Deleted 5 cards, 2 screenshots moved to the Recycle Bin, 1 screenshot file could not be moved")]
    [InlineData(0, 0, 0, "Nothing to delete: every listed card is pinned")]
    public void Summary_SaysWhatWasDone(int deleted, int recycled, int failed, string expected) =>
        WithEnglish(() => Assert.Equal(expected, DeleteListed.Summary(new ListedDeletion(deleted, recycled, failed))));

    [Fact]
    public void RecycleFailure_AndClearNote_SayTheCount() => WithEnglish(() =>
    {
        Assert.Equal("3 screenshot files could not be moved to the Recycle Bin", DeleteListed.RecycleFailure(3));
        Assert.Equal(string.Empty, DeleteListed.ClearNote(0));
        Assert.Equal("1 screenshot file moves to the Recycle Bin.", DeleteListed.ClearNote(1));
        Assert.Equal("1,204 screenshot files move to the Recycle Bin.", DeleteListed.ClearNote(1204));
    });

    private static void WithEnglish(Action body)
    {
        string previous = UiText.Language;
        try
        {
            UiText.Language = "en";
            body();
        }
        finally
        {
            UiText.Language = previous;
        }
    }

    private static ClipEntry Card(long id, bool pinned = false) =>
        new() { Id = id, Kind = ClipKind.Image, Origin = ClipOrigin.Captured, Preview = "Image", ContentHash = $"h{id}", IsPinned = pinned };

    private async Task<ClipEntry> AddAsync(byte seed, ClipOrigin origin, string name, bool onDisk = true, SourceFile? file = null)
    {
        var path = $@"C:\Shots\{name}.png";
        if (onDisk)
        {
            recycler.Has(path);
        }

        var capture = new ClipCapture
        {
            Formats = [new ClipFormatData(ClipFormatNames.Png, Enumerable.Repeat(seed, 64).ToArray())],
            CapturedAtUtc = TestData.Now.AddSeconds(seed),
            Origin = origin,
            Source = TestData.Notepad,
            File = file ?? new SourceFile(path, 1000, Written, Written, "PNG"),
        };
        return (await service.AddAsync(capture))!;
    }

    private sealed class NoClipboard : IClipboardWriter
    {
        public Task WriteAsync(IReadOnlyList<ClipFormatData> formats) => Task.CompletedTask;
    }

    private sealed class NoExporter : IImageExporter
    {
        public Task<byte[]?> ToPngAsync(IReadOnlyList<ClipFormatData> formats, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);
    }

    private sealed class FakeRecycler : IFileRecycler
    {
        private readonly Dictionary<string, FileStamp> files = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> recycled = [];

        public bool Fail { get; set; }

        public bool Throw { get; set; }

        public string? FailPath { get; set; }

        public IReadOnlyList<string> Recycled
        {
            get
            {
                lock (recycled)
                {
                    return [.. recycled];
                }
            }
        }

        public void Has(string path, long size = 1000, DateTimeOffset? modified = null) => files[path] = new FileStamp(size, modified ?? Written);

        public FileStamp? Stamp(string path) => files.TryGetValue(path, out var stamp) ? stamp : null;

        public Task<RecycleResult> RecycleAsync(IReadOnlyList<string> paths)
        {
            if (Throw)
            {
                throw new IOException("the shell is not there");
            }

            var failing = paths.Where(path => Fail || string.Equals(path, FailPath, StringComparison.OrdinalIgnoreCase)).ToList();
            lock (recycled)
            {
                recycled.AddRange(paths.Except(failing));
            }

            return Task.FromResult(new RecycleResult(paths.Count - failing.Count, failing.Count));
        }
    }
}
