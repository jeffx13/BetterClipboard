using System.Globalization;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;

namespace BetterClipboard.Windows.Integrations;

/// <summary>Keeps every new screenshot of one program in the history, also those saved while BetterClipboard was not running.</summary>
public sealed class ScreenshotsIntegration<T>(
    string name, string lastSeenState, Func<Task<T>> locate, ClipHistoryService history, Func<long> maxItemBytes) : IAsyncDisposable
    where T : class, IScreenshotFolders
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Lock lastSeenGate = new();
    private readonly CancellationTokenSource stopping = new();
    private volatile ScreenshotWatcher? watcher;
    private volatile T? folders;
    private Timer? refresh;
    private DateTimeOffset lastSeen;
    private bool enabled;

    /// <summary>The program came or went, or a screenshot was stored.</summary>
    public event EventHandler? Changed;

    /// <summary>What was found last; null before the first look.</summary>
    public T? Folders => folders;

    public IReadOnlyList<string> WatchedFolders => watcher?.WatchedFolders ?? [];

    /// <summary>Switches it on or off; the first call also starts looking for the program every five minutes.</summary>
    public Task SetEnabledAsync(bool enable) => ApplyAsync(enable);

    /// <summary>Looks where the program saves now.</summary>
    public Task RefreshAsync() => ApplyAsync(null);

    public async ValueTask DisposeAsync()
    {
        stopping.Cancel();
        await gate.WaitAsync();
        refresh?.Dispose();
        watcher?.Dispose();
        gate.Release();
    }

    private async Task ApplyAsync(bool? enable)
    {
        await gate.WaitAsync();
        try
        {
            if (stopping.IsCancellationRequested || (refresh is null && enable is null))
            {
                return;
            }

            refresh ??= new Timer(_ => _ = RefreshAsync(), null, TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(5));
            enabled = enable ?? enabled;
            bool wasPresent = folders?.IsPresent == true;
            var found = await Task.Run(locate);
            folders = found;
            if (enabled && found.IsPresent)
            {
                await WatchAsync(found);
            }
            else if (watcher is { } running)
            {
                running.Dispose();
                watcher = null;
            }

            if (!enabled)
            {
                await ForgetAsync();
            }

            if (found.IsPresent != wasPresent)
            {
                AppLog.Info($"{name} screenshots: {(found.IsPresent ? $"found; watching {WatchedFolders.Count} folder(s)" : "not found")}.");
                Changed?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"{name} screenshots: looking for their folders failed ({ex.GetType().Name}: {ex.Message}).");
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task WatchAsync(T found)
    {
        if (watcher is { } running)
        {
            if (running.Update(found))
            {
                _ = CatchUpAsync(running);
            }

            return;
        }

        // Watching starts before the last time is read: a screenshot saved in between is then seen by the watch.
        var created = new ScreenshotWatcher(found, StoreAsync, maxItemBytes);
        created.Handled += (_, writtenUtc) => _ = RememberAsync(writtenUtc);
        created.EventsLost += (_, _) => _ = CatchUpAsync(created);
        watcher = created;
        if (DateTimeOffset.TryParse(await history.GetStateValueAsync(lastSeenState), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var stored))
        {
            lock (lastSeenGate)
            {
                lastSeen = stored > lastSeen ? stored : lastSeen;
            }

            _ = CatchUpAsync(created);
        }
        else
        {
            // Switched on for the first time: from now on, not every screenshot ever taken.
            await RememberAsync(DateTimeOffset.UtcNow);
        }
    }

    private async Task CatchUpAsync(ScreenshotWatcher target)
    {
        try
        {
            DateTimeOffset since;
            lock (lastSeenGate)
            {
                since = lastSeen;
            }

            int stored = await Task.Run(() => target.CatchUpAsync(since, stopping.Token));
            if (stored > 0)
            {
                AppLog.Info($"{name} screenshots: stored {stored} saved while nobody was watching.");
            }
        }
        catch (OperationCanceledException)
        {
            // The next start goes on.
        }
        catch (Exception ex)
        {
            AppLog.Warn($"{name} screenshots: catching up failed ({ex.GetType().Name}: {ex.Message}).");
        }
    }

    private async Task<bool> StoreAsync(ClipCapture screenshot)
    {
        if (await history.AddAsync(screenshot) is null)
        {
            return false;
        }

        Changed?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private async Task RememberAsync(DateTimeOffset writtenUtc)
    {
        Task stored;
        try
        {
            lock (lastSeenGate)
            {
                if (writtenUtc <= lastSeen)
                {
                    return;
                }

                // Queued under the lock, so an earlier time never overwrites a later one.
                lastSeen = writtenUtc;
                stored = history.SetStateValueAsync(lastSeenState, writtenUtc.UtcDateTime.ToString("o", CultureInfo.InvariantCulture));
            }

            await stored;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"{name} screenshots: saving the last one's time failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Off forgets where it was: switched on again, it starts from then.</summary>
    private async Task ForgetAsync()
    {
        lock (lastSeenGate)
        {
            lastSeen = default;
        }

        if (!string.IsNullOrEmpty(await history.GetStateValueAsync(lastSeenState)))
        {
            await history.SetStateValueAsync(lastSeenState, string.Empty);
        }
    }
}
