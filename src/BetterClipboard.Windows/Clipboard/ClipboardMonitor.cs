using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Model;
using BetterClipboard.Windows.Diagnostics;
using BetterClipboard.Windows.Interop;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Clipboard;

/// <summary>Shows whether a copy was missed.</summary>
/// <param name="LockedOut">Given up because another program kept the clipboard open.</param>
public readonly record struct ClipboardMonitorStatistics(
    long Notifications, long Read, long Captured, long Superseded, long SelfWrites, long LockedOut, long Recovered);

/// <summary>
/// Turns every change of the clipboard into a capture and writes items back for pasting. When another program holds the clipboard,
/// it waits: until the next change it still holds that copy.
/// </summary>
public sealed class ClipboardMonitor : IDisposable, IClipboardWriter
{
    private const nuint RetryTimerId = 1;
    private const nuint WatchdogTimerId = 2;

    private const uint RetryMilliseconds = 10;

    private const int FastOpenAttempts = 50;

    private const uint SlowRetryMilliseconds = 100;

    private const uint DefaultWatchdogMilliseconds = 2000;

    /// <summary>Remote desktops and other clipboard tools hold the clipboard for a second at times, and a paste must not be lost then.</summary>
    private static readonly TimeSpan WriteDeadline = TimeSpan.FromSeconds(2);

    private readonly Func<CaptureOptions> optionsProvider;
    private readonly SourceAppResolver resolver;
    private readonly TimeProvider time;
    private MessageWindowThread? window;
    private uint lastHandledSequence;
    private uint selfWriteSequence;
    private int openAttempts;

    private long lockWaitStarted;

    private nint lastHolder;

    private long lateReadCount;

    private int pendingNotifications;

    private uint watchdogSuspect;

    // Statistics: written on the monitor thread only, read from any thread through Interlocked.
    private long notificationCount;
    private long readCount;
    private long capturedCount;
    private long supersededCount;
    private long selfWriteCount;
    private long lockedOutCount;
    private long recoveredCount;

    /// <summary>Asked when the change is announced: a script that copies and ends is gone at a later try.</summary>
    private SourceProcess? pendingSource;

    public ClipboardMonitor(Func<CaptureOptions> optionsProvider, SourceAppResolver resolver, TimeProvider? time = null)
    {
        this.optionsProvider = optionsProvider;
        this.resolver = resolver;
        this.time = time ?? TimeProvider.System;
    }

    public event EventHandler<ClipCapture>? Captured;

    /// <summary>Something was copied that is larger than <see cref="CaptureOptions.MaxItemBytes"/>.</summary>
    public event EventHandler? TooLarge;

    public event EventHandler<DateTimeOffset>? Seen;

    public ClipboardMonitorStatistics Statistics => new(
        Interlocked.Read(ref notificationCount),
        Interlocked.Read(ref readCount),
        Interlocked.Read(ref capturedCount),
        Interlocked.Read(ref supersededCount),
        Interlocked.Read(ref selfWriteCount),
        Interlocked.Read(ref lockedOutCount),
        Interlocked.Read(ref recoveredCount));

    /// <summary>For tests: a clipboard of its own, away from the user's.</summary>
    internal nint IsolatedDesktop { get; init; }

    internal uint WatchdogMilliseconds { get; init; } = DefaultWatchdogMilliseconds;

    internal TimeSpan MaxLockWait { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Copies that would have been lost without the slow tries.</summary>
    internal long LateReads => Interlocked.Read(ref lateReadCount);

    public void Start()
    {
        if (window is not null)
        {
            throw new InvalidOperationException("The clipboard monitor is already running.");
        }

        var host = IsolatedDesktop == 0
            ? new MessageWindowThread("Clipboard", messageOnly: true, sta: true, priority: ThreadPriority.AboveNormal)
            : new MessageWindowThread("Clipboard", messageOnly: true, sta: false, priority: ThreadPriority.AboveNormal, desktop: IsolatedDesktop);
        window = host;
        host.MessageHandler = OnMessage;
        host.InvokeAsync(() =>
        {
            if (Headless.IsOn)
            {
                return;
            }

            if (!AddClipboardFormatListener(host.Handle))
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "AddClipboardFormatListener failed.");
            }

            lastHandledSequence = GetClipboardSequenceNumber();
            SetTimer(host.Handle, WatchdogTimerId, WatchdogMilliseconds, 0);
        }).GetAwaiter().GetResult();
    }

    public Task WriteAsync(IReadOnlyList<ClipFormatData> formats)
    {
        var host = window ?? throw new InvalidOperationException("The clipboard monitor is not running.");
        return host.InvokeAsync(() => { WriteCore(host.Handle, formats, expectedSequence: null); });
    }

    public Task<bool> ReplaceIfUnchangedAsync(IReadOnlyList<ClipFormatData> formats, uint expectedSequence)
    {
        var host = window ?? throw new InvalidOperationException("The clipboard monitor is not running.");
        return host.InvokeAsync(() => WriteCore(host.Handle, formats, expectedSequence));
    }

    public void Dispose()
    {
        var host = Interlocked.Exchange(ref window, null);
        if (host is null)
        {
            return;
        }

        host.Post(() =>
        {
            KillTimer(host.Handle, WatchdogTimerId);
            KillTimer(host.Handle, RetryTimerId);
            RemoveClipboardFormatListener(host.Handle);
        });
        host.Dispose();
    }

    /// <summary>For tests, as if Windows had stopped announcing changes.</summary>
    internal Task SimulateListenerLossAsync()
    {
        var host = window ?? throw new InvalidOperationException("The clipboard monitor is not running.");
        return host.InvokeAsync(() => RemoveClipboardFormatListener(host.Handle));
    }

    /// <returns>Null for a message that is not its own.</returns>
    private nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        var host = window;
        if (host is null)
        {
            return null;
        }

        if (msg == WM_CLIPBOARDUPDATE)
        {
            Interlocked.Increment(ref notificationCount);
            pendingNotifications++;

            pendingSource = FindSource();

            // A newer change makes a pending retry moot: read the newest state right now.
            KillTimer(host.Handle, RetryTimerId);
            openAttempts = 0;
            CaptureNow(host.Handle);
            return 0;
        }

        if (msg == WM_TIMER && (nuint)wParam == RetryTimerId)
        {
            KillTimer(host.Handle, RetryTimerId);
            CaptureNow(host.Handle);
            return 0;
        }

        if (msg == WM_TIMER && (nuint)wParam == WatchdogTimerId)
        {
            CheckWatchdog(host.Handle);
            return 0;
        }

        return null;
    }

    private void CaptureNow(nint hwnd)
    {
        // Cheap pre-check without opening the clipboard.
        uint sequence = GetClipboardSequenceNumber();
        if (sequence == lastHandledSequence)
        {
            // These announced copies that a later one had already replaced.
            Interlocked.Add(ref supersededCount, pendingNotifications);
            pendingNotifications = 0;
            pendingSource = null;
            return;
        }

        // Only writing makes this window the owner of the clipboard, so while it is, the content is its own, even when another
        // program has touched it since: Explorer does that when something is pasted into its box for renaming.
        if (sequence == selfWriteSequence || GetClipboardOwner() == hwnd)
        {
            lastHandledSequence = sequence;
            pendingSource = null;
            Settle(ref selfWriteCount);
            Seen?.Invoke(this, time.GetUtcNow());
            return;
        }

        // Before opening, so that the clipboard is not held meanwhile.
        var source = pendingSource ?? FindSource();

        if (!OpenClipboard(hwnd))
        {
            if (openAttempts++ == 0)
            {
                lockWaitStarted = time.GetTimestamp();
            }

            lastHolder = GetOpenClipboardWindow();
            var waited = time.GetElapsedTime(lockWaitStarted);
            if (waited < MaxLockWait)
            {
                // Most hold it for milliseconds. Windows' own history sometimes takes seconds.
                SetTimer(hwnd, RetryTimerId, openAttempts < FastOpenAttempts ? RetryMilliseconds : SlowRetryMilliseconds, 0);
            }
            else
            {
                lastHandledSequence = sequence;
                openAttempts = 0;
                pendingSource = null;
                Settle(ref lockedOutCount);
                AppLog.Warn($"Clipboard stayed locked for {(long)waited.TotalMilliseconds} ms ({DescribeHolder(lastHolder)}); change #{sequence} not captured.");
            }

            return;
        }

        // Read before the counters reset below: whether this read needed the slow retries, and how long it waited.
        bool late = openAttempts >= FastOpenAttempts;
        long lateMilliseconds = late ? (long)time.GetElapsedTime(lockWaitStarted).TotalMilliseconds : 0;

        ClipboardReadResult result;
        try
        {
            // Asked again now that nobody can change the clipboard, so they belong to exactly this content.
            sequence = GetClipboardSequenceNumber();
            source = resolver.ProcessOf(GetClipboardOwner()) ?? source;
            result = ClipboardReader.Read(optionsProvider());
        }
        finally
        {
            CloseClipboard();
        }

        lastHandledSequence = sequence;
        openAttempts = 0;
        pendingSource = null;
        Settle(ref readCount);
        Seen?.Invoke(this, time.GetUtcNow());
        if (late)
        {
            // The log tells who keeps the clipboard so long that a copy is nearly lost.
            Interlocked.Increment(ref lateReadCount);
            AppLog.Info($"Clipboard change #{sequence} read after {lateMilliseconds} ms: {DescribeHolder(lastHolder)} kept the clipboard open until then.");
        }

        if (result.ExcludedByProducer)
        {
            AppLog.Info($"Skipped a copy marked private by '{source?.Name ?? "unknown"}'.");
            return;
        }

        if (result.TooLarge)
        {
            AppLog.Info("A copy was too large to keep.");
            TooLarge?.Invoke(this, EventArgs.Empty);
        }

        if (result.Formats.Count == 0)
        {
            return;
        }

        Interlocked.Increment(ref capturedCount);
        Captured?.Invoke(this, new ClipCapture
        {
            Formats = result.Formats,
            CapturedAtUtc = time.GetUtcNow(),
            // Not before the content is read: the next copy may already be on its way.
            Source = source is { } process ? resolver.Describe(process) : null,
            Origin = ClipOrigin.Captured,
            PlainTextOnly = result.PlainTextOnly,
            ClipboardSequence = sequence,
        });
    }

    private void Settle(ref long outcome)
    {
        Interlocked.Increment(ref outcome);
        if (pendingNotifications > 1)
        {
            Interlocked.Add(ref supersededCount, pendingNotifications - 1);
        }

        pendingNotifications = 0;
    }

    private void CheckWatchdog(nint hwnd)
    {
        // A retry is in flight, so the listener demonstrably works; the retry settles that change.
        if (pendingNotifications > 0)
        {
            watchdogSuspect = 0;
            return;
        }

        uint sequence = GetClipboardSequenceNumber();
        if (sequence == lastHandledSequence || sequence == selfWriteSequence)
        {
            watchdogSuspect = 0;
            return;
        }

        if (sequence != watchdogSuspect)
        {
            // The copying program may still hold the clipboard, so the announcement gets one more round.
            watchdogSuspect = sequence;
            return;
        }

        watchdogSuspect = 0;
        Interlocked.Increment(ref recoveredCount);
        AppLog.Warn($"Clipboard change #{sequence} arrived without a notification; recovering it and re-registering the listener.");
        RemoveClipboardFormatListener(hwnd);
        if (!AddClipboardFormatListener(hwnd))
        {
            AppLog.Warn($"Re-registering the clipboard listener failed (error {Marshal.GetLastPInvokeError()}).");
        }

        pendingSource = FindSource();
        openAttempts = 0;
        CaptureNow(hwnd);
    }

    /// <returns>Null when nobody can tell.</returns>
    private SourceProcess? FindSource()
    {
        nint owner = GetClipboardOwner();
        return owner != 0 ? resolver.ProcessOf(owner) : resolver.ForegroundGuess(GetForegroundWindow());
    }

    /// <summary>For the log; never the content.</summary>
    private unsafe string DescribeHolder(nint holder)
    {
        if (holder == 0)
        {
            return "a window that could not be told";
        }

        // A window that closed meanwhile has no class and no process any more; the handle alone still tells repeats apart.
        char* buffer = stackalloc char[128];
        int length = GetClassName(holder, buffer, 128);
        string windowClass = length > 0 ? new string(buffer, 0, length) : "a closed window";
        string? process = resolver.ProcessOf(holder)?.Name;
        string service = string.Equals(windowClass, "CLIPBRDWNDCLASS", StringComparison.Ordinal)
                         && string.Equals(process, "svchost", StringComparison.OrdinalIgnoreCase)
            ? ": Windows' clipboard history service"
            : string.Empty;
        return $"window 0x{holder:X} ({windowClass}{(process is null ? string.Empty : " of " + process)}{service})";
    }

    private bool WriteCore(nint hwnd, IReadOnlyList<ClipFormatData> formats, uint? expectedSequence)
    {
        if (Headless.IsOn)
        {
            Headless.Written = Headless.ClipboardIsHeld ? throw new IOException("Another program holds the clipboard.") : formats;
            return true;
        }

        var waited = Stopwatch.StartNew();
        while (!OpenClipboard(hwnd))
        {
            if (waited.Elapsed > WriteDeadline)
            {
                throw new IOException($"The clipboard is locked by {DescribeHolder(GetOpenClipboardWindow())}.");
            }

            Thread.Sleep(15);
        }

        try
        {
            if (expectedSequence is { } expected && GetClipboardSequenceNumber() != expected)
            {
                return false;
            }

            if (!EmptyClipboard())
            {
                throw new Win32Exception(Marshal.GetLastPInvokeError(), "EmptyClipboard failed.");
            }

            foreach (var format in formats)
            {
                if (ClipFormatNames.IsPrivacyMarker(format.Name))
                {
                    continue;
                }

                uint id = ClipboardFormatRegistry.GetOrRegisterId(format.Name);
                if (id == 0 || ClipboardFormatRegistry.IsHandleFormat(id))
                {
                    continue;
                }

                PlaceFormat(id, format.Name, format.Data);
            }

            if (expectedSequence is not null)
            {
                foreach (string marker in new[] { ClipFormatNames.CanIncludeInHistory, ClipFormatNames.CanUploadToCloud })
                {
                    PlaceFormat(ClipboardFormatRegistry.GetOrRegisterId(marker), marker, new byte[4]);
                }
            }
        }
        finally
        {
            CloseClipboard();
        }

        // After closing, because closing counts the number up once more. The announcement comes to this thread, so it cannot be
        // handled before this line.
        selfWriteSequence = GetClipboardSequenceNumber();
        return true;
    }

    private static void PlaceFormat(uint id, string name, byte[] data)
    {
        nint memory = GlobalAlloc(GMEM_MOVEABLE, (nuint)Math.Max(1, data.Length));
        if (memory == 0)
        {
            throw new OutOfMemoryException($"GlobalAlloc failed for {data.Length:N0} bytes ({name}).");
        }

        nint pointer = GlobalLock(memory);
        if (pointer == 0)
        {
            GlobalFree(memory);
            throw new OutOfMemoryException($"GlobalLock failed ({name}).");
        }

        try
        {
            Marshal.Copy(data, 0, pointer, data.Length);
        }
        finally
        {
            GlobalUnlock(memory);
        }

        // Ownership passes to the system only on success; on failure the block is still ours to free.
        if (SetClipboardData(id, memory) == 0)
        {
            int error = Marshal.GetLastPInvokeError(); // read before GlobalFree overwrites it
            GlobalFree(memory);
            AppLog.Warn($"SetClipboardData failed for '{name}' (error {error}).");
        }
    }
}
