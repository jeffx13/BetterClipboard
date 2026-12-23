using System.Collections.Concurrent;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Windows.Clipboard;
using BetterClipboard.Windows.Interop;

namespace BetterClipboard.Windows.Tests;

[Collection(IsolatedClipboardCollection.Name)]
public sealed class ClipboardCaptureTests : IDisposable
{
    private readonly IsolatedClipboard isolation = new();
    private readonly ConcurrentQueue<string> captured = new();

    public void Dispose() => isolation.Dispose();

    [Fact]
    public async Task QuickSuccessiveCopies_AreAllCaptured()
    {
        using var monitor = StartMonitor();
        using var producer = new ClipboardProducer(isolation);
        var copies = Enumerable.Range(1, 25).Select(i => $"quick copy {i}").ToArray();

        // A test build compiles the reading code at its first use, which takes longer than the pause between two copies.
        await producer.WriteBurstAsync(["first copy"]);
        await WaitUntil(monitor, () => captured.Count == 1);

        await producer.WriteBurstAsync(copies, TimeSpan.FromMilliseconds(20));
        await WaitUntil(monitor, () => captured.Count > copies.Length);

        Assert.Equal(["first copy", .. copies], captured.ToArray());
        Assert.Equal(0, monitor.Statistics.Superseded);
        Assert.Equal(copies.Length + 1, monitor.Statistics.Notifications);
    }

    [Fact]
    public async Task ZeroDelayBurst_IsFullyAccountedFor()
    {
        using var monitor = StartMonitor();
        using var producer = new ClipboardProducer(isolation);
        var burst = Enumerable.Range(1, 40).Select(i => $"burst {i}").ToArray();

        await producer.WriteBurstAsync(burst);
        await WaitUntil(monitor, () => monitor.Statistics.Notifications == burst.Length && Balanced(monitor.Statistics));

        var stats = monitor.Statistics;
        TestContext.Current.TestOutputHelper?.WriteLine($"zero-delay burst of {burst.Length}: {stats}");
        Assert.Equal(burst[^1], captured.Last());
        Assert.Equal(stats.Captured, captured.Count);
        Assert.Equal(burst.Length, stats.Read + stats.Superseded);

        // Captured texts appear in the order they were copied (a subsequence of the burst).
        var indexes = captured.Select(text => Array.IndexOf(burst, text)).ToArray();
        Assert.DoesNotContain(-1, indexes);
        Assert.Equal(indexes.Order(), indexes);
        Assert.Equal(indexes.Distinct().Count(), indexes.Length);
    }

    /// <summary>The rate depends on the PC, so only what holds at every speed is asserted.</summary>
    [Fact(Explicit = true)]
    public async Task CaptureRate_BySpeedOfCopying()
    {
        double[] gapsMs = [0, 0.05, 0.1, 0.25, 0.5, 0.75, 1, 2, 5];
        var output = TestContext.Current.TestOutputHelper;
        output?.WriteLine("gap (ms) | captured of 100, per round | overwritten before read | locked out");
        foreach (var gapMs in gapsMs)
        {
            var rounds = new List<ClipboardMonitorStatistics>();
            for (int round = 0; round < 3; round++)
            {
                captured.Clear();
                using var monitor = StartMonitor();
                using var producer = new ClipboardProducer(isolation);
                var copies = Enumerable.Range(1, 100).Select(i => $"rate {gapMs} {round} {i}").ToArray();

                await producer.WriteBurstAsync(copies, TimeSpan.FromMilliseconds(gapMs));
                await WaitUntil(monitor, () => monitor.Statistics.Notifications == copies.Length && Balanced(monitor.Statistics));

                var stats = monitor.Statistics;
                Assert.Equal(copies.Length, stats.Read + stats.Superseded + stats.LockedOut);
                Assert.Equal(copies[^1], captured.Last());
                rounds.Add(stats);
            }

            output?.WriteLine($"{gapMs,8} | {string.Join(", ", rounds.Select(r => r.Captured)),-26} | {string.Join(", ", rounds.Select(r => r.Superseded)),-22} | {string.Join(", ", rounds.Select(r => r.LockedOut))}");
        }
    }

    [Fact]
    public async Task Watchdog_RecoversAndReRegistersADeafListener()
    {
        using var monitor = StartMonitor(watchdogMilliseconds: 100);
        using var producer = new ClipboardProducer(isolation);
        await monitor.SimulateListenerLossAsync();

        await producer.WriteBurstAsync(["copied while the listener was deaf"]);
        await WaitUntil(monitor, () => captured.Contains("copied while the listener was deaf"));
        Assert.Equal(1, monitor.Statistics.Recovered);
        Assert.Equal(0, monitor.Statistics.Notifications);

        await producer.WriteBurstAsync(["heard normally again"]);
        await WaitUntil(monitor, () => captured.Contains("heard normally again"));
        Assert.Equal(1, monitor.Statistics.Notifications);
        Assert.Equal(1, monitor.Statistics.Recovered);
    }

    [Fact]
    public async Task TooLargeCopy_IsTold()
    {
        int told = 0;
        using var monitor = StartMonitor(maxItemBytes: 100);
        monitor.TooLarge += (_, _) => Interlocked.Increment(ref told);
        using var producer = new ClipboardProducer(isolation);
        await producer.WriteBurstAsync([new string('x', 100)]);
        await WaitUntil(monitor, () => Volatile.Read(ref told) == 1);
        Assert.Empty(captured);

        await producer.WriteBurstAsync(["small"]);
        await WaitUntil(monitor, () => captured.Contains("small"));
        Assert.Equal(1, Volatile.Read(ref told));
    }

    [Fact]
    public async Task OwnWrite_IsIgnoredButForeignCopyIsCaptured()
    {
        using var monitor = StartMonitor();
        using var producer = new ClipboardProducer(isolation);

        await monitor.WriteAsync([new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode("pasted from history"))]);
        await WaitUntil(monitor, () => monitor.Statistics.SelfWrites == 1);
        await producer.WriteBurstAsync(["copied by another app"]);
        await WaitUntil(monitor, () => captured.Count == 1);

        Assert.Equal(["copied by another app"], captured.ToArray());
    }

    /// <summary>File Explorer's rename box does it at every paste.</summary>
    [Fact]
    public async Task OwnWrite_ChangedWithoutEmptying_IsStillOwn()
    {
        using var monitor = StartMonitor();
        using var producer = new ClipboardProducer(isolation);

        await monitor.WriteAsync([new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode("pasted from history"))]);
        await WaitUntil(monitor, () => monitor.Statistics.SelfWrites == 1);
        Assert.True(await producer.ChangeWithoutEmptyingAsync("touched by the paste target"), "SetClipboardData without EmptyClipboard was refused.");
        Assert.Equal("touched by the paste target", await producer.ReadTextAsync());
        await WaitUntil(monitor, () => monitor.Statistics.SelfWrites == 2);
        await producer.WriteBurstAsync(["copied by another app"]);
        await WaitUntil(monitor, () => captured.Count == 1);

        Assert.Equal(["copied by another app"], captured.ToArray());
        await WaitUntil(monitor, () => Balanced(monitor.Statistics));
    }

    [Fact]
    public async Task DelayedRendering_IsRenderedOnDemandAndCaptured()
    {
        using var monitor = StartMonitor();
        using var producer = new ClipboardProducer(isolation);

        await producer.PromiseAsync("rendered only when asked");
        await WaitUntil(monitor, () => captured.Count == 1);

        Assert.Equal("rendered only when asked", captured.Single());
        Assert.Equal(1, producer.RendersServed);
    }

    /// <summary>Windows' own clipboard history holds it for longer than half a second at times.</summary>
    [Fact]
    public async Task ACopyHeldOpenForSeconds_IsReadOnceLetGo()
    {
        using var monitor = StartMonitor();
        using var producer = new ClipboardProducer(isolation);

        // A round whose reader came first proves nothing, so the next one tries again.
        for (int round = 1; round <= 3 && monitor.LateReads == 0; round++)
        {
            await producer.WriteThenHoldAsync($"held copy {round}", TimeSpan.FromMilliseconds(1500));
            await WaitUntil(monitor, () => captured.Count == round && Balanced(monitor.Statistics));
        }

        Assert.True(monitor.LateReads >= 1, $"The holder never held first in 3 rounds; {monitor.Statistics}.");
        Assert.Equal(0, monitor.Statistics.LockedOut);
        Assert.Equal(captured.Count, monitor.Statistics.Captured);
        Assert.All(captured, text => Assert.StartsWith("held copy", text, StringComparison.Ordinal));
    }

    [Fact]
    public async Task ACopyHeldPastTheWait_IsCountedAsLockedOut()
    {
        using var monitor = StartMonitor(maxLockWait: TimeSpan.FromMilliseconds(400));
        using var producer = new ClipboardProducer(isolation);

        for (int round = 1; round <= 3 && monitor.Statistics.LockedOut == 0; round++)
        {
            await producer.WriteThenHoldAsync($"held too long {round}", TimeSpan.FromMilliseconds(1200));
            await WaitUntil(monitor, () => monitor.Statistics.Notifications == round && Balanced(monitor.Statistics));
        }

        Assert.Equal(1, monitor.Statistics.LockedOut);
        await producer.WriteBurstAsync(["after the holder"]);
        await WaitUntil(monitor, () => captured.Contains("after the holder") && Balanced(monitor.Statistics));
    }

    [Fact]
    public async Task OwnWrite_ReachesOtherProgramsWithEveryFormat()
    {
        using var monitor = StartMonitor();
        var received = new TaskCompletionSource<ClipCapture>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var other = new ClipboardMonitor(() => new CaptureOptions(), new SourceAppResolver()) { IsolatedDesktop = isolation.Desktop };
        other.Captured += (_, capture) => received.TrySetResult(capture);
        other.Start();
        ClipFormatData[] formats =
        [
            new(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode("both formats")),
            new(ClipFormatNames.Html, "Version:0.9\r\n<b>both formats</b>"u8.ToArray()),
        ];

        await monitor.WriteAsync(formats);
        var capture = await received.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.All(formats, format => Assert.Equal(format.Data, capture.Find(format.Name)!.Data.Take(format.Data.Length)));
        Assert.Empty(captured);
    }

    [Fact]
    public async Task PicturesOff_MarkupIsKeptUnlessItBelongsToAPicture()
    {
        var kept = new ConcurrentQueue<string>();
        using var monitor = new ClipboardMonitor(() => new CaptureOptions { CaptureImages = false }, new SourceAppResolver()) { IsolatedDesktop = isolation.Desktop };
        monitor.Captured += (_, capture) => kept.Enqueue(string.Join(' ', capture.Formats.Select(format => $"{format.Name} {format.Data.Length}")));
        monitor.Start();
        using var producer = new ClipboardProducer(isolation);

        await producer.WriteFormatsAsync((ClipFormatNames.Html, "<img src='a.png'>"u8.ToArray()), (ClipFormatNames.Dib, TrimCopiedTextTests.OnePixelDib()));
        await WaitUntil(monitor, () => monitor.Statistics.Read == 1);
        await producer.WriteFormatsAsync((ClipFormatNames.Html, "<b>x</b>"u8.ToArray()));
        await WaitUntil(monitor, () => monitor.Statistics.Read == 2 && !kept.IsEmpty);
        Assert.Equal([$"{ClipFormatNames.Html} 8"], kept);
    }

    /// <summary>Remote desktops and other clipboard tools hold the clipboard for a while: a paste must wait, not get lost.</summary>
    [Fact]
    public async Task OwnWrite_WaitsForAProgramThatHoldsTheClipboard()
    {
        using var monitor = StartMonitor();
        using var other = new ClipboardProducer(isolation);
        var holding = other.WriteThenHoldAsync("held", TimeSpan.FromMilliseconds(700));
        await WaitUntil(monitor, () => monitor.Statistics.Notifications > 0);

        await monitor.WriteAsync([new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode("pasted"))]);
        await holding;

        Assert.Equal("pasted", await other.ReadTextAsync());
    }

    [Fact]
    public async Task EveryChange_CountsAsSeen_AlsoOneNotKept()
    {
        using var monitor = StartMonitor();
        using var producer = new ClipboardProducer(isolation);
        int seen = 0;
        monitor.Seen += (_, _) => Interlocked.Increment(ref seen);

        await monitor.WriteAsync([new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode("pasted"))]);
        await WaitUntil(monitor, () => Volatile.Read(ref seen) == 1);
        await producer.WriteFormatsAsync(
            (ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode("a password")), (ClipFormatNames.ExcludeFromMonitor, new byte[4]));
        await WaitUntil(monitor, () => Volatile.Read(ref seen) == 2);
        await producer.WriteBurstAsync(["an ordinary copy"]);
        await WaitUntil(monitor, () => Volatile.Read(ref seen) == 3 && !captured.IsEmpty);

        Assert.Equal(["an ordinary copy"], captured);
    }

    private ClipboardMonitor StartMonitor(uint watchdogMilliseconds = 2000, TimeSpan? maxLockWait = null, long maxItemBytes = 1_000_000)
    {
        var monitor = new ClipboardMonitor(() => new CaptureOptions { MaxItemBytes = maxItemBytes }, new SourceAppResolver())
        {
            IsolatedDesktop = isolation.Desktop,
            WatchdogMilliseconds = watchdogMilliseconds,
            MaxLockWait = maxLockWait ?? TimeSpan.FromSeconds(10),
        };
        monitor.Captured += (_, capture) => captured.Enqueue(UnicodeTextCodec.Decode(capture.Find(ClipFormatNames.UnicodeText)!.Data));
        monitor.Start();
        return monitor;
    }

    private static bool Balanced(ClipboardMonitorStatistics s) =>
        s.Notifications == s.Read + s.SelfWrites + s.LockedOut - s.Recovered + s.Superseded;

    private async Task WaitUntil(ClipboardMonitor monitor, Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Timed out. Captured {captured.Count}; {monitor.Statistics}.");
            await Task.Delay(10, TestContext.Current.CancellationToken);
        }
    }
}
