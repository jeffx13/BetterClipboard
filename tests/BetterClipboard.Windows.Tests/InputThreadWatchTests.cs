using System.Diagnostics;
using BetterClipboard.Windows.Input;
using BetterClipboard.Windows.Interop;

namespace BetterClipboard.Windows.Tests;

public sealed class InputThreadWatchTests
{
    [Fact]
    public void Ready_AQuickWindow_GetsItsKeysWhenTheSettleTimeEnds()
    {
        var window = new FakeWindow();
        var wait = window.WaitUntilReady(settleLeft: TimeSpan.FromMilliseconds(40));

        Assert.True(wait.Done);
        Assert.InRange(wait.Waited.TotalMilliseconds, 40, 41);

        // Not pinged during the settle time: a window answers while it is still restoring its focus.
        Assert.Equal(1, window.Pings);
    }

    [Fact]
    public void Ready_SettleTimeOver_OneAnswerSuffices()
    {
        var window = new FakeWindow();
        var wait = window.WaitUntilReady(settleLeft: TimeSpan.FromMilliseconds(-10));

        Assert.True(wait.Done);
        Assert.Equal(1, window.Pings);
        Assert.True(wait.Waited < TimeSpan.FromMilliseconds(1), $"Ready after {wait.Waited.TotalMilliseconds} ms");
    }

    [Fact]
    public void Ready_ABusyWindow_GetsItsKeysOnceItAnswers()
    {
        var window = new FakeWindow { BusyUntil = TimeSpan.FromMilliseconds(300) };
        var wait = window.WaitUntilReady(settleLeft: TimeSpan.FromMilliseconds(40));

        Assert.True(wait.Done);
        Assert.InRange(wait.Waited.TotalMilliseconds, 300, 301);
        Assert.Equal(1, window.Pings);
    }

    /// <summary>
    /// Right after an activation even an idle window answers slowly for a while; waiting for quick answers would only delay the
    /// paste.
    /// </summary>
    [Fact]
    public void Ready_SlowAnswers_DoNotKeepTheKeysBack()
    {
        var window = new FakeWindow { SlowUntil = TimeSpan.FromMilliseconds(120), SlowReply = TimeSpan.FromMilliseconds(3) };
        var wait = window.WaitUntilReady(settleLeft: TimeSpan.FromMilliseconds(40));

        Assert.True(wait.Done);
        Assert.InRange(wait.Waited.TotalMilliseconds, 43, 44);
        Assert.Equal(1, window.Pings);
    }

    [Fact]
    public void Ready_NoAnswer_EndsAtTheCap()
    {
        var window = new FakeWindow { NeverAnswers = true };
        var settle = TimeSpan.FromMilliseconds(40);
        var wait = window.WaitUntilReady(settle);

        Assert.False(wait.Done);
        Assert.Equal((settle + InputThreadWatch.ReadyCap).TotalMilliseconds, wait.Waited.TotalMilliseconds, precision: 3);
    }

    [Fact]
    public void Ready_HungWindow_PacedPings_EndAtTheCap()
    {
        var window = new FakeWindow { Hung = true };
        var wait = window.WaitUntilReady(settleLeft: TimeSpan.Zero);

        Assert.False(wait.Done);
        Assert.Equal(InputThreadWatch.ReadyCap.TotalMilliseconds, wait.Waited.TotalMilliseconds, precision: 3);
        Assert.InRange(window.Pings, 190, 210);
    }

    [Fact]
    public void Ready_ClosedWindow_EndsTheWait()
    {
        var window = new FakeWindow { ClosesAt = TimeSpan.FromMilliseconds(10) };
        var wait = window.WaitUntilReady(settleLeft: TimeSpan.FromMilliseconds(40));

        Assert.False(wait.Done);
        Assert.True(wait.Waited < InputThreadWatch.ReadyCap);
        Assert.Equal(0, window.Pings);
    }

    [Fact]
    public void Ready_Cancelled_Throws()
    {
        var window = new FakeWindow();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => window.WaitUntilReady(TimeSpan.FromMilliseconds(40), cancellation.Token));
        Assert.Equal(TimeSpan.Zero, window.Now);
    }

    [Fact]
    public void Taken_AQuickWindow_IsReleasedAfterTheLeastHold()
    {
        var window = new FakeWindow();
        var wait = window.WaitUntilTaken();

        Assert.True(wait.Done);
        Assert.InRange(wait.Waited.TotalMilliseconds, InputThreadWatch.MinimumHold.TotalMilliseconds, 26);
        Assert.Equal(5, window.Pings);
    }

    [Fact]
    public void Taken_ABusyWindow_KeepsCtrlDownUntilItAnswersAtOnce()
    {
        var window = new FakeWindow { BusyUntil = TimeSpan.FromMilliseconds(300) };
        var wait = window.WaitUntilTaken();

        Assert.True(wait.Done);
        Assert.InRange(wait.Waited.TotalMilliseconds, 300 + InputThreadWatch.MinimumHold.TotalMilliseconds, 330);
    }

    [Fact]
    public void Taken_ABacklog_KeepsCtrlDown()
    {
        var window = new FakeWindow { SlowUntil = TimeSpan.FromMilliseconds(150), SlowReply = TimeSpan.FromMilliseconds(4) };
        var wait = window.WaitUntilTaken();

        Assert.True(wait.Done);
        Assert.True(wait.Waited.TotalMilliseconds >= 150 + (2 * InputThreadWatch.PingInterval.TotalMilliseconds), $"Released after {wait.Waited.TotalMilliseconds} ms");

        // Released by the quick answers, well before the fallback would have.
        Assert.True(wait.Waited < TimeSpan.FromMilliseconds(4) + InputThreadWatch.HoldFallback, $"Released after {wait.Waited.TotalMilliseconds} ms");
    }

    [Fact]
    public void Taken_AnswersThatStaySlow_ReleaseAfterTheFallback()
    {
        var reply = TimeSpan.FromMilliseconds(4);
        var window = new FakeWindow { SlowUntil = TimeSpan.FromSeconds(10), SlowReply = reply };
        var wait = window.WaitUntilTaken();

        // The first answer comes at 4 ms; then one every ping interval plus the answer's time.
        double first = reply.TotalMilliseconds;
        double earliest = first + InputThreadWatch.HoldFallback.TotalMilliseconds;
        Assert.True(wait.Done);
        Assert.InRange(wait.Waited.TotalMilliseconds, earliest, earliest + InputThreadWatch.PingInterval.TotalMilliseconds + reply.TotalMilliseconds);
        Assert.True(window.Pings >= InputThreadWatch.FallbackAnswers);
    }

    /// <summary>It did not show that it goes on taking messages, so the fallback does not count.</summary>
    [Fact]
    public void Taken_AWindowThatStopsAnswering_IsHeldToTheCap()
    {
        var window = new FakeWindow { HungFrom = TimeSpan.FromMilliseconds(1) };
        var wait = window.WaitUntilTaken();

        Assert.False(wait.Done);
        Assert.Equal(InputThreadWatch.HoldCap.TotalMilliseconds, wait.Waited.TotalMilliseconds, precision: 3);
    }

    [Fact]
    public void Taken_NoAnswer_ReleasedAtTheCap()
    {
        var window = new FakeWindow { NeverAnswers = true };
        var wait = window.WaitUntilTaken();

        Assert.False(wait.Done);
        Assert.Equal(InputThreadWatch.HoldCap.TotalMilliseconds, wait.Waited.TotalMilliseconds, precision: 3);
    }

    [Fact]
    public void Taken_ClosedWindow_ReleasedAtOnce()
    {
        var window = new FakeWindow { NeverAnswers = true, ClosesAt = TimeSpan.Zero };
        var wait = window.WaitUntilTaken();

        Assert.False(wait.Done);
        Assert.Equal(0, window.Pings);
    }

    [Fact]
    public void Taken_Cancelled_Throws()
    {
        var window = new FakeWindow();
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() => window.WaitUntilTaken(cancellation.Token));
    }

    [Fact]
    public void Ping_ARealWindow_AnswersFromItsMessageLoop()
    {
        using var window = new MessageWindowThread("Input thread watch test");
        var answer = InputThreadWatch.Ping(window.Handle, TimeSpan.FromSeconds(30));

        Assert.NotNull(answer);
        Assert.True(answer < TimeSpan.FromSeconds(30));
        Assert.Null(InputThreadWatch.Ping(0, TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public void Waits_ARealBusyThread_EndAfterItsWork()
    {
        using var window = new MessageWindowThread("Input thread watch test");

        var finishedAt = Busy(window, TimeSpan.FromMilliseconds(250));
        var ready = InputThreadWatch.WaitUntilReady(window.Handle, TimeSpan.Zero);
        Assert.True(ready.Done);
        Assert.NotEqual(0, finishedAt());

        finishedAt = Busy(window, TimeSpan.FromMilliseconds(250));
        var taken = InputThreadWatch.WaitUntilTaken(window.Handle);
        Assert.True(taken.Done);
        Assert.NotEqual(0, finishedAt());
    }

    [Fact]
    public void KeyboardWindow_FallsBackToTheTarget()
    {
        using var window = new MessageWindowThread("Input thread watch test");
        Assert.Equal(window.Handle, InputThreadWatch.KeyboardWindow(window.Handle));
        Assert.Equal(0, InputThreadWatch.KeyboardWindow(0));
    }

    private static Func<long> Busy(MessageWindowThread window, TimeSpan duration)
    {
        long end = 0;
        using var started = new ManualResetEventSlim();
        Assert.True(window.Post(() =>
        {
            started.Set();
            Thread.Sleep(duration);
            Volatile.Write(ref end, Stopwatch.GetTimestamp());
        }));

        // The pings must find the thread busy, so the wait starts only once the work has.
        Assert.True(started.Wait(TimeSpan.FromSeconds(30)), "The window thread did not start the work within 30 s");
        return () => Volatile.Read(ref end);
    }

    /// <summary>The clock moves only when a ping or a pause moves it.</summary>
    private sealed class FakeWindow
    {
        private TimeSpan now;

        public TimeSpan Now => now;

        public int Pings { get; private set; }

        public TimeSpan BusyUntil { get; init; }

        public TimeSpan SlowUntil { get; init; }

        public TimeSpan SlowReply { get; init; }

        /// <summary>Each ping waits its whole timeout.</summary>
        public bool NeverAnswers { get; init; }

        /// <summary>Each ping fails at once.</summary>
        public bool Hung { get; init; }

        public TimeSpan? HungFrom { get; init; }

        public TimeSpan? ClosesAt { get; init; }

        public InputThreadWait WaitUntilReady(TimeSpan settleLeft, CancellationToken cancellationToken = default) =>
            InputThreadWatch.WaitUntilReady(Ping, () => now, Sleep, Exists, settleLeft, cancellationToken);

        public InputThreadWait WaitUntilTaken(CancellationToken cancellationToken = default) =>
            InputThreadWatch.WaitUntilTaken(Ping, () => now, Sleep, Exists, cancellationToken);

        private TimeSpan? Ping(TimeSpan timeout)
        {
            Pings++;
            // A hung or closed window fails at once (SMTO_ABORTIFHUNG; an invalid handle).
            if (Hung || (HungFrom is { } hungFrom && now >= hungFrom) || !Exists())
            {
                return null;
            }

            TimeSpan reply = NeverAnswers ? TimeSpan.MaxValue
                : now < BusyUntil ? BusyUntil - now + TimeSpan.FromMilliseconds(0.1)
                : now < SlowUntil ? SlowReply
                : TimeSpan.FromMilliseconds(0.1);
            if (reply > timeout)
            {
                now += timeout;
                return null;
            }

            now += reply;
            return reply;
        }

        private void Sleep(TimeSpan pause) => now += pause;

        private bool Exists() => ClosesAt is not { } closes || now < closes;
    }
}
