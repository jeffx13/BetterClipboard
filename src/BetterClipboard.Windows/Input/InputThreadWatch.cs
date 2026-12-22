using System.Diagnostics;
using System.Runtime.InteropServices;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

public readonly record struct InputThreadWait(bool Done, TimeSpan Waited);

/// <summary>
/// Whether a window is taking its keys, asked by sending it an empty message: it only answers between two others. Ctrl has to stay
/// down until it has taken the V.
/// </summary>
public static class InputThreadWatch
{
    public static readonly TimeSpan PingInterval = TimeSpan.FromMilliseconds(5);

    /// <summary>An answer this fast means nothing else is waiting.</summary>
    private static readonly TimeSpan QuickReply = TimeSpan.FromMilliseconds(2);

    private const int QuickRepliesToRelease = 3;

    public static readonly TimeSpan MinimumHold = TimeSpan.FromMilliseconds(20);

    public static readonly TimeSpan HoldFallback = TimeSpan.FromMilliseconds(200);

    public const int FallbackAnswers = 5;

    public static readonly TimeSpan ReadyCap = TimeSpan.FromSeconds(1);

    /// <summary>Whatever the user types meanwhile would arrive with Ctrl, so this ends even when the window never answers.</summary>
    public static readonly TimeSpan HoldCap = TimeSpan.FromSeconds(1);

    public static nint KeyboardWindow(nint target)
    {
        uint thread = target == 0 ? 0 : GetWindowThreadProcessId(target, out _);
        var info = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>() };
        if (thread != 0 && GetGUIThreadInfo(thread, ref info))
        {
            if (info.hwndFocus != 0)
            {
                return info.hwndFocus;
            }

            if (info.hwndActive != 0)
            {
                return info.hwndActive;
            }
        }

        return target;
    }

    /// <summary>Not asked while the window settles: it answers then too, although its box does not have the keyboard back yet.</summary>
    /// <param name="settleLeft">What is left of that time.</param>
    public static InputThreadWait WaitUntilReady(nint window, TimeSpan settleLeft, CancellationToken cancellationToken = default)
    {
        long start = Stopwatch.GetTimestamp();
        return WaitUntilReady(timeout => Ping(window, timeout), () => Stopwatch.GetElapsedTime(start), PreciseDelay.Wait, () => IsWindow(window), settleLeft, cancellationToken);
    }

    public static InputThreadWait WaitUntilTaken(nint window, CancellationToken cancellationToken = default)
    {
        long start = Stopwatch.GetTimestamp();
        return WaitUntilTaken(timeout => Ping(window, timeout), () => Stopwatch.GetElapsedTime(start), PreciseDelay.Wait, () => IsWindow(window), cancellationToken);
    }

    /// <param name="ping">Null when there was no answer.</param>
    internal static InputThreadWait WaitUntilReady(
        Func<TimeSpan, TimeSpan?> ping, Func<TimeSpan> elapsed, Action<TimeSpan> sleep, Func<bool> exists, TimeSpan settleLeft, CancellationToken cancellationToken)
    {
        // A paste cancelled already (the app exiting) does not sleep the settle time first.
        cancellationToken.ThrowIfCancellationRequested();
        if (settleLeft > TimeSpan.Zero)
        {
            sleep(settleLeft);
        }
        else
        {
            settleLeft = TimeSpan.Zero;
        }

        var deadline = settleLeft + ReadyCap;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = elapsed();
            if (now >= deadline || !exists())
            {
                return new InputThreadWait(false, now);
            }

            // The ping itself waits for a busy thread, up to the cap: any answer means it pumps its messages again.
            var reply = ping(deadline - now);
            now = elapsed();
            if (reply is not null)
            {
                return new InputThreadWait(true, now);
            }

            // No answer: the cap passed during the ping, or a hung window failed it at once — paced, so it is not spun on.
            var pause = deadline - now < PingInterval ? deadline - now : PingInterval;
            if (pause > TimeSpan.Zero)
            {
                sleep(pause);
            }
        }
    }

    /// <param name="ping">Null when there was no answer.</param>
    internal static InputThreadWait WaitUntilTaken(
        Func<TimeSpan, TimeSpan?> ping, Func<TimeSpan> elapsed, Action<TimeSpan> sleep, Func<bool> exists, CancellationToken cancellationToken)
    {
        int quick = 0;
        int answers = 0;
        TimeSpan? firstAnswer = null;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var now = elapsed();
            if (now >= HoldCap || !exists())
            {
                return new InputThreadWait(false, now);
            }

            var reply = ping(HoldCap - now);
            now = elapsed();
            if (reply is { } answer)
            {
                firstAnswer ??= now;
                answers++;
                quick = answer <= QuickReply ? quick + 1 : 0;
            }
            else
            {
                quick = 0;
            }

            if (firstAnswer is { } first
                && ((quick >= QuickRepliesToRelease && now - first >= MinimumHold)
                    || (answers >= FallbackAnswers && now - first >= HoldFallback)))
            {
                return new InputThreadWait(true, now);
            }

            // Paced, so the thread gets time to take its messages between two pings; never past the cap.
            var pause = HoldCap - now < PingInterval ? HoldCap - now : PingInterval;
            if (pause > TimeSpan.Zero)
            {
                sleep(pause);
            }
        }
    }

    /// <returns>Null when there was no answer.</returns>
    internal static TimeSpan? Ping(nint window, TimeSpan timeout)
    {
        uint milliseconds = (uint)Math.Clamp(Math.Ceiling(timeout.TotalMilliseconds), 1, int.MaxValue);
        long start = Stopwatch.GetTimestamp();
        return SendMessageTimeout(window, WM_NULL, 0, 0, SMTO_ABORTIFHUNG, milliseconds, out _) != 0
            ? Stopwatch.GetElapsedTime(start)
            : null;
    }
}
