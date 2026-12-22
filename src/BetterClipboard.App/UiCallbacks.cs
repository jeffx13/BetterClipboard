using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using BetterClipboard.Core.Diagnostics;
using Microsoft.UI.Dispatching;

namespace BetterClipboard.App;

/// <summary>
/// Logs what a callback throws and goes on. An exception that leaves a queued callback, a timer's tick or an event of an AppWindow
/// ends the process at once, without a word in the log.
/// </summary>
internal static class UiCallbacks
{
    private const int FullReports = 3;
    private const int LaterReports = 100;

    private static readonly ConcurrentDictionary<string, int> Failures = new();

    /// <summary>Use this for every TryEnqueue.</summary>
    public static bool TryEnqueueGuarded(
        this DispatcherQueue queue, DispatcherQueueHandler callback, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        TryEnqueueGuarded(queue, DispatcherQueuePriority.Normal, callback, member, file, line);

    public static bool TryEnqueueGuarded(
        this DispatcherQueue queue, DispatcherQueuePriority priority, DispatcherQueueHandler callback,
        [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0) =>
        queue.TryEnqueue(priority, () => Run(callback.Invoke, member, file, line));

    /// <summary>Use this as the body of every Tick, Changed and Closing.</summary>
    public static void Run(Action work, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        try
        {
            work();
        }
        catch (Exception ex)
        {
            Report(ex, member, file, line);
        }
    }

    public static void Report(Exception exception, [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        string place = $"{member} ({Path.GetFileName(file)}:{line})";

        // A timer that always fails must not fill the disk.
        int count = Failures.AddOrUpdate(place, 1, (_, before) => before + 1);
        if (count <= FullReports)
        {
            AppLog.Error($"A callback failed: {place}.", exception);
        }
        else if (count % LaterReports == 0)
        {
            AppLog.Error($"A callback has failed {count:N0} times: {place}.");
        }
    }
}
