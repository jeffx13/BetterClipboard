using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;

namespace BetterClipboard.Core.Services;

public sealed class PictureTextBackfill : IDisposable
{
    private readonly ClipHistoryService history;
    private readonly TimeSpan pause;
    private readonly object gate = new();
    private readonly Queue<long> fresh = new();
    private readonly HashSet<long> failed = [];
    private readonly Thread thread;
    private CancellationTokenSource? reading;
    private bool enabled;
    private bool panelOpen;
    private bool disposed;
    private bool idle;

    public PictureTextBackfill(ClipHistoryService history, TimeSpan pause)
    {
        this.history = history;
        this.pause = pause;
        thread = new Thread(Run) { Name = "Picture text", IsBackground = true, Priority = ThreadPriority.Lowest };
        thread.Start();
    }

    public void SetEnabled(bool on)
    {
        lock (gate)
        {
            enabled = on;
            idle = false;
            if (!on)
            {
                reading?.Cancel();
            }

            Monitor.PulseAll(gate);
        }
    }

    public void SetPanelOpen(bool open)
    {
        lock (gate)
        {
            panelOpen = open;
            if (open)
            {
                reading?.Cancel();
            }

            Monitor.PulseAll(gate);
        }
    }

    public void Add(long id)
    {
        lock (gate)
        {
            if (!enabled || disposed)
            {
                return;
            }

            fresh.Enqueue(id);
            idle = false;
            Monitor.PulseAll(gate);
        }
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            reading?.Cancel();
            Monitor.PulseAll(gate);
        }

        thread.Join(TimeSpan.FromSeconds(2));
    }

    private void Run()
    {
        while (true)
        {
            CancellationToken token;
            lock (gate)
            {
                while (!disposed && !(enabled && !panelOpen && !idle))
                {
                    Monitor.Wait(gate);
                }

                if (disposed)
                {
                    return;
                }

                reading = new CancellationTokenSource();
                token = reading.Token;
            }

            try
            {
                long id = NextPicture();
                if (id == 0)
                {
                    SetIdle();
                    continue;
                }

                var result = history.GetPictureTextAsync(id, token).GetAwaiter().GetResult();
                if (result.Outcome == PictureTextOutcome.NoLanguage)
                {
                    SetIdle();
                }
                else if (result.Outcome == PictureTextOutcome.Failed)
                {
                    failed.Add(id);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Reading the text of pictures in the background failed ({ex.GetType().Name}: {ex.Message}).");
                SetIdle();
            }
            finally
            {
                lock (gate)
                {
                    reading?.Dispose();
                    reading = null;
                    if (!disposed && pause > TimeSpan.Zero)
                    {
                        Monitor.Wait(gate, pause);
                    }
                }
            }
        }
    }

    private void SetIdle()
    {
        lock (gate)
        {
            idle = true;
        }
    }

    private long NextPicture()
    {
        lock (gate)
        {
            while (fresh.TryDequeue(out long next))
            {
                if (!failed.Contains(next))
                {
                    return next;
                }
            }
        }

        return history.Store.FindUnreadPictures(failed.Count + 1).FirstOrDefault(id => !failed.Contains(id));
    }
}
