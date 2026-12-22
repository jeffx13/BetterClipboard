using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>
/// Waits that end on time: <see cref="Task.Delay(TimeSpan)"/> rounds up to the next tick of the clock, up to 16 ms late, which a
/// paste would feel.
/// </summary>
internal static class PreciseDelay
{
    /// <summary>On a thread of the pool, so that the caller's own stays free.</summary>
    public static Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken = default) =>
        delay <= TimeSpan.Zero ? Task.CompletedTask : Task.Run(() => Wait(delay), cancellationToken);

    public static void Wait(TimeSpan delay)
    {
        if (delay <= TimeSpan.Zero)
        {
            return;
        }

        // An unnamed timer for this one wait: creating one costs microseconds, and nothing can be left armed afterwards.
        nint timer = CreateWaitableTimerEx(0, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_SET_AND_WAIT);
        if (timer == 0)
        {
            Thread.Sleep(delay);
            return;
        }

        try
        {
            // Negative = relative to now, in 100-ns units: exactly what a TimeSpan's ticks count.
            long due = -delay.Ticks;
            uint limit = (uint)Math.Min(int.MaxValue, Math.Ceiling(delay.TotalMilliseconds) + 1000);
            if (!SetWaitableTimerEx(timer, in due, 0, 0, 0, 0, 0) || WaitForSingleObject(timer, limit) != WAIT_OBJECT_0)
            {
                // Refused or failed: the plain sleep still keeps the promised minimum.
                Thread.Sleep(delay);
            }
        }
        finally
        {
            CloseHandle(timer);
        }
    }
}
