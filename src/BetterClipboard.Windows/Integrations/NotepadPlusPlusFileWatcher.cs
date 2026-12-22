using System.Runtime.InteropServices;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.NotepadPlusPlus;
using BetterClipboard.Windows.Interop;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Integrations;

/// <summary>Notices every file that is opened in Notepad++, by asking it whenever its title changes.</summary>
public sealed class NotepadPlusPlusFileWatcher : IDisposable
{
    private static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(5);

    private const nuint ScanTimerId = 1;

    private const nuint LookTimerId = 2;

    private const uint LookDelayMs = 150;

    private readonly Func<string, string, DateTimeOffset, Task> deliver;
    private readonly Func<uint, ProgramCheck>? verify;
    private readonly string windowClass;
    private readonly Dictionary<uint, Watched> processes = [];
    private readonly HashSet<uint> refused = [];
    private readonly WinEventProc hookCallback;
    private readonly nint hookPointer;
    private MessageWindowThread? thread;
    private DateTimeOffset startedUtc;
    private bool disposed;

    public NotepadPlusPlusFileWatcher(Func<string, string, DateTimeOffset, Task> deliver, Func<uint, ProgramCheck>? verify = null, string windowClass = NotepadPlusPlusClient.WindowClass)
    {
        this.deliver = deliver;
        this.verify = verify;
        this.windowClass = windowClass;

        // Kept in a field for the hook's lifetime: the pointer handed to Windows must never outlive the delegate.
        hookCallback = OnWinEvent;
        hookPointer = Marshal.GetFunctionPointerForDelegate(hookCallback);
    }

    public void Start()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (thread is not null)
        {
            throw new InvalidOperationException("The Notepad++ file watcher was already started.");
        }

        startedUtc = DateTimeOffset.UtcNow;
        thread = new MessageWindowThread("Notepad++ files") { MessageHandler = OnMessage };
        thread.Post(() =>
        {
            SetTimer(thread.Handle, ScanTimerId, (uint)ScanInterval.TotalMilliseconds, 0);
            Scan();
        });
    }

    public Task ScanNowAsync() => thread is { } running ? running.InvokeAsync(Scan) : Task.CompletedTask;

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (thread is { } running)
        {
            try
            {
                running.InvokeAsync(() =>
                {
                    KillTimer(running.Handle, ScanTimerId);
                    KillTimer(running.Handle, LookTimerId);
                    foreach (var watched in processes.Values)
                    {
                        watched.Dispose();
                    }

                    processes.Clear();
                }).Wait(TimeSpan.FromSeconds(5));
            }
            catch (AggregateException)
            {
                // The thread is gone already; nothing of it is left to clean.
            }

            running.Dispose();
        }

        GC.KeepAlive(hookCallback);
    }

    /// <returns>Null for a message that is not its own.</returns>
    private nint? OnMessage(uint message, nint wParam, nint lParam)
    {
        if (message != WM_TIMER)
        {
            return null;
        }

        if ((nuint)wParam == ScanTimerId)
        {
            Scan();
        }
        else if ((nuint)wParam == LookTimerId && thread is { } running)
        {
            KillTimer(running.Handle, LookTimerId);
            foreach (var watched in processes.Values)
            {
                Look(watched);
            }
        }

        return 0;
    }

    private void Scan()
    {
        if (disposed)
        {
            return;
        }

        try
        {
            var windows = NotepadPlusPlusClient.FindWindows(windowClass);
            var alive = windows.Select(w => w.ProcessId).ToHashSet();
            foreach (var gone in processes.Keys.Where(pid => !alive.Contains(pid)).ToList())
            {
                processes[gone].Dispose();
                processes.Remove(gone);
            }

            refused.IntersectWith(alive);
            foreach (var (window, processId) in windows)
            {
                if (!processes.ContainsKey(processId))
                {
                    Open(window, processId);
                }
            }

            foreach (var watched in processes.Values)
            {
                Look(watched);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Looking for Notepad++ failed ({ex.GetType().Name}: {ex.Message}).");
        }
    }

    private void Open(nint window, uint processId)
    {
        var client = NotepadPlusPlusClient.TryOpen(window, processId, verify, out var problem);
        if (client is null)
        {
            if (refused.Add(processId))
            {
                AppLog.Info($"Not asking Notepad++ which files it opens: {problem}.");
            }

            return;
        }

        // One that started while this ran was started to open these files. What an older one opened before is not known.
        IReadOnlyList<string> startupFiles = client.StartTime() is { } started && started >= startedUtc - TimeSpan.FromSeconds(10)
            ? NotepadPlusPlusCommandLine.FilesToOpen(client.CommandLine())
            : [];
        nint hook = SetWinEventHook(EVENT_OBJECT_NAMECHANGE, EVENT_OBJECT_NAMECHANGE, 0, hookPointer, processId, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        processes[processId] = new Watched(client, new NotepadPlusPlusOpenTracker(startupFiles), hook);
    }

    private void Look(Watched watched)
    {
        try
        {
            if (!IsWindow(watched.Client.Window))
            {
                return;
            }

            string title = watched.Client.Title();
            int? count = watched.Client.OpenCount();
            if (watched.Tracker.HasBaseline && count == watched.LastCount && title == watched.LastTitle)
            {
                return;
            }

            IReadOnlyList<string>? opened = null;
            if (count is not null && count == watched.LastCount && watched.Client.CurrentId() is { } front)
            {
                // A look at the document in front is enough, unless it is a new one.
                opened = watched.Tracker.ObserveFront(front, watched.Client.PathOf);
            }

            watched.LastCount = count;
            watched.LastTitle = title;
            if (opened is null)
            {
                if (watched.Client.Documents() is not { } documents)
                {
                    // Busy or hung right now: the next look tries again.
                    watched.LastCount = null;
                    return;
                }

                opened = watched.Tracker.Observe(documents.Ids, documents.Current, IsWindowVisible(watched.Client.Window), watched.Client.PathOf);
            }

            foreach (var path in opened)
            {
                _ = DeliverAsync(path, watched.Client.ExecutablePath);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Asking Notepad++ about its documents failed ({ex.GetType().Name}: {ex.Message}).");
        }
    }

    private async Task DeliverAsync(string path, string executable)
    {
        try
        {
            await deliver(path, executable, DateTimeOffset.UtcNow).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Recording a file opened in Notepad++ failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>A moment later, so that several files opened at once are one look.</summary>
    private void OnWinEvent(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint eventThread, uint eventTime)
    {
        try
        {
            if (idObject != 0 || idChild != 0 || thread is not { } running || !processes.Values.Any(w => w.Client.Window == hwnd))
            {
                return;
            }

            SetTimer(running.Handle, LookTimerId, LookDelayMs, 0);
        }
        catch (Exception ex)
        {
            // Never let an exception unwind into user32.
            AppLog.Warn($"A Notepad++ title event failed ({ex.GetType().Name}).");
        }
    }

    private sealed class Watched(NotepadPlusPlusClient client, NotepadPlusPlusOpenTracker tracker, nint hook) : IDisposable
    {
        public NotepadPlusPlusClient Client { get; } = client;

        public NotepadPlusPlusOpenTracker Tracker { get; } = tracker;

        public int? LastCount { get; set; }

        public string? LastTitle { get; set; }

        public void Dispose()
        {
            if (hook != 0)
            {
                UnhookWinEvent(hook);
            }

            Client.Dispose();
        }
    }
}
