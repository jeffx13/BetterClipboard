using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;

namespace BetterClipboard.Core.Services;

/// <summary>Reads the text in stored pictures one after another, the newest first, so that searches find it; never while the panel is open.</summary>
public sealed class PictureTextBackfill : IDisposable
{
    private readonly ClipHistoryService history;
    private readonly TimeSpan pause;
    private readonly object gate = new();
    private readonly HashSet<long> unreadable = [];
    private readonly Thread thread;
    private CancellationTokenSource? reading;
    private bool enabled;
    private bool panelOpen;
    private bool allRead;
    private bool disposed;

    /// <param name="pause">Rest between two pictures.</param>
    public PictureTextBackfill(ClipHistoryService history, TimeSpan pause)
    {
        this.history = history;
        this.pause = pause;
        thread = new Thread(Run) { Name = "Picture text", IsBackground = true, Priority = ThreadPriority.Lowest };
        thread.Start();
    }

    public void SetEnabled(bool on) => Change(() =>
    {
        enabled = on;
        allRead = false;
    });

    public void SetPanelOpen(bool open) => Change(() => panelOpen = open);

    /// <summary>There may be new pictures.</summary>
    public void Wake() => Change(() => allRead = false);

    public void Dispose()
    {
        Change(() => disposed = true);
        thread.Join(TimeSpan.FromSeconds(2));
    }

    private void Change(Action change)
    {
        lock (gate)
        {
            change();
            if (disposed || panelOpen || !enabled)
            {
                reading?.Cancel();
            }

            Monitor.PulseAll(gate);
        }
    }

    private void Run()
    {
        while (true)
        {
            using var stop = new CancellationTokenSource();
            lock (gate)
            {
                while (!disposed && (!enabled || panelOpen || allRead))
                {
                    Monitor.Wait(gate);
                }

                if (disposed)
                {
                    return;
                }

                reading = stop;
                allRead = true;
            }

            bool more = false;
            try
            {
                more = ReadNext(stop.Token);
            }
            catch (OperationCanceledException)
            {
                more = true;
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Reading the text of pictures stopped: {ex.Message}");
            }

            lock (gate)
            {
                reading = null;
                allRead &= !more;
                if (more && !disposed && pause > TimeSpan.Zero)
                {
                    Monitor.Wait(gate, pause);
                }
            }
        }
    }

    /// <returns>Whether it is worth going on.</returns>
    private bool ReadNext(CancellationToken stop)
    {
        long id = history.Store.FindUnreadPictures(unreadable.Count + 1).FirstOrDefault(id => !unreadable.Contains(id));
        if (id == 0)
        {
            return false;
        }

        var result = history.GetPictureTextAsync(id, stop).GetAwaiter().GetResult();
        if (result.Outcome == PictureTextOutcome.Failed)
        {
            unreadable.Add(id);
        }

        return result.Outcome != PictureTextOutcome.NoLanguage;
    }
}
