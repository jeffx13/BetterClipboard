using System.Collections.Concurrent;
using System.Globalization;
using BetterClipboard.Core.Integrations;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Imaging;
using BetterClipboard.Windows.Integrations;

namespace BetterClipboard.Windows.Tests;

/// <summary>What becomes of files that appear in the folders of a screenshot program.</summary>
public sealed class ScreenshotWatcherTests : IDisposable
{
    private const string SnippingTool = @"C:\Program Files\WindowsApps\SnippingTool\SnippingTool.exe";

    private readonly TempDirectory temp = new();
    private readonly string folder;
    private readonly WindowsScreenshotsLocation windows;
    private readonly ConcurrentQueue<ClipCapture> stored = new();
    private readonly ConcurrentQueue<DateTimeOffset> handled = new();

    public ScreenshotWatcherTests()
    {
        folder = temp.Folder("Screenshots");
        windows = new WindowsScreenshotsLocation(folder, SnippingTool);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => temp.Dispose();

    [Fact]
    public async Task Windows_EachToolsFile_IsStoredOnceUnderItsName()
    {
        using var watcher = Watch(windows);
        Assert.Equal([folder], watcher.WatchedFolders);
        var snip = await SaveAsync("BC-TEST Screenshot 2026-10-01 093015.png", 1);
        await Wait.UntilAsync(() => stored.Count == 1);
        await SaveAsync("BC-TEST Screenshot (5).png", 2);
        await Wait.UntilAsync(() => stored.Count == 2);
        await SaveAsync("BC-TEST other.png", 3);
        await Wait.UntilAsync(() => stored.Count == 3);
        await LateEventsAsync();

        var all = stored.ToArray();
        Assert.Equal(["Snipping Tool", "Win+PrtScn", "Screenshots folder"], all.Select(c => c.Source!.DisplayName));
        Assert.Equal(("SnippingTool", SnippingTool), (all[0].Source!.ProcessName, all[0].Source!.ExecutablePath));
        Assert.All(all, c => Assert.Equal(ClipOrigin.WindowsScreenshot, c.Origin));
        Assert.All(all, c => Assert.Equal([ClipFormatNames.Png, ClipFormatNames.DibV5], c.Formats.Select(f => f.Name)));
        Assert.Equal(snip, all[0].Formats[0].Data);
        Assert.Equal(new SourceFile(In("BC-TEST Screenshot 2026-10-01 093015.png"), snip.Length, all[0].File!.CreatedUtc, all[0].CapturedAtUtc, "PNG"), all[0].File);
        Assert.Equal(all.Select(c => c.CapturedAtUtc), handled);
    }

    [Fact]
    public async Task ShareX_OnlyItsScreenshotsAreTaken()
    {
        var shareX = new ShareXInstallation(true, @"C:\ShareX\ShareX.exe", temp.Path, [new ShareXFolderRule(folder, "%y-%mo")], "-thumbnail");
        var month = temp.Folder("Screenshots", "2026-09");
        temp.Folder("Screenshots", "Camera-Roll");
        using var watcher = Watch(shareX);
        await SaveAsync(@"2026-09\shot-thumbnail.png", 1);
        await SaveAsync(@"Camera-Roll\photo.png", 2);
        await File.WriteAllBytesAsync(Path.Combine(month, "recording.mp4"), [0, 0, 0, 24], Token);
        await SaveAsync(@"2026-09\Code_AbCdEf1234.png", 3);
        await Wait.UntilAsync(() => !stored.IsEmpty);
        await LateEventsAsync();

        var shot = Assert.Single(stored);
        Assert.Equal((ClipOrigin.ShareX, new SourceAppInfo("ShareX", @"C:\ShareX\ShareX.exe", "ShareX")), (shot.Origin, shot.Source));
        Assert.Equal(Path.Combine(month, "Code_AbCdEf1234.png"), shot.File!.Path);
    }

    [Fact]
    public async Task AFileBeingWritten_IsWaitedFor_AndItsWriterNeverLockedOut()
    {
        using var watcher = Watch(windows);
        var png = await TestPictures.PngAsync(64, 48, 4);
        var path = In("BC-TEST Screenshot 2026-10-01 120000.png");
        await File.WriteAllBytesAsync(path, png[..(png.Length / 2)], Token);
        for (int i = 0; i < 40; i++)
        {
            await using (new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.Read))
            {
            }

            await Task.Delay(10, Token);
        }

        Assert.Empty(stored);
        await using (var rest = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
        {
            rest.Write(png, png.Length / 2, png.Length - (png.Length / 2));
        }

        await Wait.UntilAsync(() => !stored.IsEmpty);
        await LateEventsAsync();
        Assert.Equal(png, Assert.Single(stored).Formats[0].Data);
    }

    /// <summary>An old picture brought into the folder is no new screenshot, and does not move the time the next start goes on from.</summary>
    [Fact]
    public async Task FilesCopiedOrMovedIn_AreLeftAlone()
    {
        using var watcher = Watch(windows);
        var elsewhere = temp.Folder("Elsewhere");
        foreach (var name in new[] { "copied.png", "moved.png" })
        {
            var path = Path.Combine(elsewhere, name);
            await File.WriteAllBytesAsync(path, await TestPictures.PngAsync(16, 16, (byte)name.Length), Token);
            File.SetLastWriteTimeUtc(path, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        }

        File.Copy(Path.Combine(elsewhere, "copied.png"), In("copied.png"));
        File.Move(Path.Combine(elsewhere, "moved.png"), In("moved.png"));
        var shot = await SaveAsync("BC-TEST Screenshot (4).png", 7);
        await Wait.UntilAsync(() => !stored.IsEmpty);
        await LateEventsAsync();
        Assert.Equal(shot, Assert.Single(stored).Formats[0].Data);
        Assert.Single(handled);
    }

    [Fact]
    public async Task OtherFilesRecordingsAndRenames_AddNothing()
    {
        using var watcher = Watch(windows);
        await File.WriteAllBytesAsync(In("Screen Recording.mp4"), [0, 0, 0, 24], Token);
        await File.WriteAllTextAsync(In("desktop.ini"), "[.ShellClassInfo]", Token);
        temp.Folder("Screenshots", "Sorted");
        await SaveAsync(@"Sorted\BC-TEST Screenshot (1).png", 1);
        await File.WriteAllBytesAsync(In("recording.gif"), await TestPictures.AnimatedGifAsync(), Token);
        await Wait.UntilAsync(() => handled.Count == 1);

        var shot = await SaveAsync("BC-TEST Screenshot (9).png", 8);
        await Wait.UntilAsync(() => stored.Count == 1);
        File.Move(In("BC-TEST Screenshot (9).png"), In("BC-TEST bug report.png"));
        await LateEventsAsync();
        Assert.Equal(shot, Assert.Single(stored).Formats[0].Data);
        Assert.Equal(2, handled.Count);
    }

    [Fact]
    public async Task ARefusedScreenshot_IsDealtWith_AFailedOneComesAgain()
    {
        bool fails = false;
        using var watcher = Watch(windows, _ => fails ? throw new IOException("BC-TEST disk full") : Task.FromResult(false));
        await SaveAsync("BC-TEST Screenshot (1).png", 1);
        await Wait.UntilAsync(() => handled.Count == 1);

        fails = true;
        await SaveAsync("BC-TEST Screenshot (2).png", 2);
        await LateEventsAsync();
        Assert.Single(handled);
        fails = false;
        await watcher.CatchUpAsync(DateTimeOffset.UtcNow.AddMinutes(-1), Token);
        Assert.Equal(2, handled.Count);
    }

    [Fact]
    public async Task CatchUp_TakesWhatIsNewer_OldestFirst()
    {
        var now = DateTime.UtcNow;
        for (int hours = 1; hours <= 4; hours++)
        {
            await SaveAsync($"BC-TEST Screenshot ({hours}).png", (byte)hours);
            File.SetLastWriteTimeUtc(In($"BC-TEST Screenshot ({hours}).png"), now.AddHours(-hours));
        }

        using var watcher = Watch(windows);
        var since = new DateTimeOffset(now.AddHours(-3.5), TimeSpan.Zero);
        Assert.Equal(3, await watcher.CatchUpAsync(since, Token));
        Assert.Equal([now.AddHours(-3), now.AddHours(-2), now.AddHours(-1)], stored.Select(c => c.CapturedAtUtc.UtcDateTime));
        Assert.Equal(0, await watcher.CatchUpAsync(since, Token));
    }

    [Fact]
    public async Task AFolder_IsWatchedOnceItExists_AlsoAfterItWasDeleted()
    {
        var later = windows with { Folder = Path.Combine(temp.Path, "Later") };
        using var watcher = Watch(later);
        Assert.Empty(watcher.WatchedFolders);
        for (byte round = 1; round <= 2; round++)
        {
            Assert.False(watcher.Update(later));
            Directory.CreateDirectory(later.Folder);
            Assert.True(watcher.Update(later));
            await File.WriteAllBytesAsync(Path.Combine(later.Folder, "BC-TEST Screenshot (1).png"), await TestPictures.PngAsync(8, 8, round), Token);
            await Wait.UntilAsync(() => stored.Count == round);
            Directory.Delete(later.Folder, recursive: true);
            await Wait.UntilAsync(() => watcher.WatchedFolders.Count == 0);
        }

        // Deleted while a save is just being reported, Windows ends the watch in another way.
        for (int round = 0; round < 50; round++)
        {
            Directory.CreateDirectory(later.Folder);
            Assert.True(watcher.Update(later));
            File.WriteAllText(Path.Combine(later.Folder, "BC-TEST.txt"), string.Empty);
            Directory.Delete(later.Folder, recursive: true);
            await Wait.UntilAsync(() => watcher.WatchedFolders.Count == 0);
        }
    }

    private string In(string name) => Path.Combine(folder, name);

    private async Task<byte[]> SaveAsync(string name, byte seed)
    {
        var png = await TestPictures.PngAsync(8 + seed, 8, seed);
        await File.WriteAllBytesAsync(In(name), png, Token);
        return png;
    }

    /// <summary>Long enough for further events of the same save.</summary>
    private static Task LateEventsAsync() => Task.Delay(400, Token);

    private ScreenshotWatcher Watch(IScreenshotFolders folders, Func<ClipCapture, Task<bool>>? store = null)
    {
        var watcher = new ScreenshotWatcher(
            folders,
            store ?? (capture =>
            {
                stored.Enqueue(capture);
                return Task.FromResult(true);
            }),
            () => long.MaxValue)
        {
            SettleDelay = TimeSpan.FromMilliseconds(50),
        };
        watcher.Handled += (_, when) => handled.Enqueue(when);
        return watcher;
    }
}

/// <summary>The screenshots of one program in a real history: the first start, later ones, switching off, and the copy that comes with a file.</summary>
public sealed class ScreenshotsIntegrationTests : IAsyncLifetime
{
    private const string LastSeen = "screenshots.last_seen_utc";

    private readonly TempDirectory temp = new();
    private WindowsScreenshotsLocation location = null!;
    private ClipHistoryService history = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public ValueTask InitializeAsync()
    {
        location = new WindowsScreenshotsLocation(temp.Folder("Screenshots"), null);
        history = new ClipHistoryService(temp.OpenStore(), new ClipboardPictures(), () => new CaptureRules { Retention = RetentionPolicy.Unlimited });
        history.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await history.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public async Task TheFirstStart_StoresOnlyWhatComesAfter()
    {
        await SaveAsync("BC-TEST Screenshot (1).png", 1, DateTime.UtcNow.AddHours(-1));
        await using var screenshots = Create();
        var before = DateTimeOffset.UtcNow;
        await screenshots.SetEnabledAsync(true);
        Assert.Equal([location.Folder!], screenshots.WatchedFolders);
        var started = await LastSeenAsync();
        Assert.InRange(started, before, DateTimeOffset.UtcNow);

        await SaveAsync("BC-TEST Screenshot (2).png", 2);
        await Wait.UntilAsync(async () => (await StoredAsync()).Count > 0);
        Assert.Equal((ClipOrigin.WindowsScreenshot, "Win+PrtScn"), (await StoredAsync()).Select(e => (e.Origin, e.SourceAppName!)).Single());
        await Wait.UntilAsync(async () => await LastSeenAsync() > started);
    }

    [Fact]
    public async Task ALaterStart_CatchesUp()
    {
        // Whole seconds: the history keeps milliseconds, a file finer ones.
        var last = new DateTime(DateTime.UtcNow.AddMinutes(-10).Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
        await history.SetStateValueAsync(LastSeen, last.ToString("o", CultureInfo.InvariantCulture));
        foreach (int minutes in new[] { -1, 1, 2, 3 })
        {
            await SaveAsync($"BC-TEST Screenshot 2026-10-01 09{minutes + 1:00}00.png", (byte)(minutes + 10), last.AddMinutes(minutes));
        }

        await using var screenshots = Create();
        await screenshots.SetEnabledAsync(true);
        await Wait.UntilAsync(async () => await LastSeenAsync() == last.AddMinutes(3));
        Assert.Equal([last.AddMinutes(3), last.AddMinutes(2), last.AddMinutes(1)], (await StoredAsync()).Select(e => e.LastUsedUtc.UtcDateTime));
    }

    [Fact]
    public async Task SwitchedOff_ItForgets_AndStartsFreshLater()
    {
        await using var screenshots = Create();
        await screenshots.SetEnabledAsync(true);
        await screenshots.SetEnabledAsync(false);
        Assert.Empty(screenshots.WatchedFolders);
        Assert.Equal(DateTimeOffset.MinValue, await LastSeenAsync());

        await SaveAsync("BC-TEST Screenshot (5).png", 5, DateTime.UtcNow.AddSeconds(-5));
        await screenshots.SetEnabledAsync(true);
        await Task.Delay(300, Token);
        Assert.Empty(await StoredAsync());
    }

    [Fact]
    public async Task AFolderMadeLater_IsFoundByARefresh_WithTheScreenshotThatMadeIt()
    {
        location = location with { Folder = Path.Combine(temp.Path, "Pictures", "Screenshots") };
        await using var screenshots = Create();
        await screenshots.SetEnabledAsync(true);
        Assert.Empty(screenshots.WatchedFolders);

        temp.Folder("Pictures", "Screenshots");
        await SaveAsync("BC-TEST Screenshot (1).png", 6);
        await screenshots.RefreshAsync();
        Assert.Equal([location.Folder!], screenshots.WatchedFolders);
        await Wait.UntilAsync(async () => (await StoredAsync()).Count == 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheCopyAndTheFile_AreOneItem(bool alphaIsZero)
    {
        const int width = 24, height = 16;
        var pixels = TestPictures.Pixels(width, height, 7);
        var copy = await history.AddAsync(new ClipCapture
        {
            Formats = [alphaIsZero ? new ClipFormatData(ClipFormatNames.Dib, GdiCapture(pixels, width, height)) : new ClipFormatData(ClipFormatNames.DibV5, DibImage.CreateDibV5(pixels, width, height))],
            CapturedAtUtc = DateTimeOffset.UtcNow.AddSeconds(-1),
            Source = new SourceAppInfo("SnippingTool", null, "Snipping Tool"),
            Origin = ClipOrigin.Captured,
        });
        await using var screenshots = Create();
        await screenshots.SetEnabledAsync(true);
        await File.WriteAllBytesAsync(Path.Combine(location.Folder!, "BC-TEST Screenshot 2026-10-01 120500.png"), await TestPictures.PngAsync(width, height, 7), Token);
        await Wait.UntilAsync(async () => (await history.QueryAsync(new ClipQuery(), Token)).Any(entry => entry.UseCount == 2));

        var entry = Assert.Single(await history.QueryAsync(new ClipQuery(), Token));
        Assert.Equal((copy!.Id, "Snipping Tool"), (entry.Id, entry.SourceAppName));
        Assert.Single(await StoredAsync());
    }

    [Fact]
    public async Task AProgramSeenOnce_IsLookedForThereAgain()
    {
        var asked = new List<string?>();
        foreach (string? found in (string?[])[null, @"D:\Tools\ShareX\ShareX.exe", null])
        {
            await LastPlace.LocateAsync(history, "test.executable", last => { asked.Add(last); return found ?? last; }, executable => executable);
        }

        Assert.Equal([null, null, @"D:\Tools\ShareX\ShareX.exe"], asked);
    }

    private ScreenshotsIntegration<WindowsScreenshotsLocation> Create() => new("Test", LastSeen, () => Task.FromResult(location), history, () => long.MaxValue);

    private Task<IReadOnlyList<ClipEntry>> StoredAsync() => history.QueryAsync(new ClipQuery { Filter = ClipFilter.Snipping }, Token);

    private async Task SaveAsync(string name, byte seed, DateTime? writtenUtc = null)
    {
        var path = Path.Combine(location.Folder!, name);
        await File.WriteAllBytesAsync(path, await TestPictures.PngAsync(8, 8, seed), Token);
        if (writtenUtc is { } time)
        {
            File.SetLastWriteTimeUtc(path, time);
        }
    }

    private async Task<DateTimeOffset> LastSeenAsync() =>
        DateTimeOffset.TryParse(await history.GetStateValueAsync(LastSeen), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var value)
            ? value
            : DateTimeOffset.MinValue;

    /// <summary>A packed 32-bit BI_RGB bitmap, bottom row first, with 0 in every fourth byte.</summary>
    private static byte[] GdiCapture(byte[] pixels, int width, int height)
    {
        var dib = new byte[40 + pixels.Length];
        BitConverter.GetBytes(40).CopyTo(dib, 0);
        BitConverter.GetBytes(width).CopyTo(dib, 4);
        BitConverter.GetBytes(height).CopyTo(dib, 8);
        dib[12] = 1;
        dib[14] = 32;
        BitConverter.GetBytes(pixels.Length).CopyTo(dib, 20);
        int stride = width * 4;
        for (int row = 0; row < height; row++)
        {
            Array.Copy(pixels, row * stride, dib, 40 + ((height - 1 - row) * stride), stride);
        }

        for (int i = 43; i < dib.Length; i += 4)
        {
            dib[i] = 0;
        }

        return dib;
    }
}
