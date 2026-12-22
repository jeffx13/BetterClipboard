using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Services;
using BetterClipboard.Windows.Interop;
using ZstdSharp;

namespace BetterClipboard.Windows.Integrations;

/// <summary>
/// Stores every prompt sent to one agent, reading only what was added to its files. Files that stay open while they are written,
/// like Codex's sessions, announce nothing and keep their old size in the folder, so those in use are also opened every few
/// seconds.
/// </summary>
public sealed class AgentPromptsIntegration : IAsyncDisposable
{
    private static readonly TimeSpan HotPollInterval = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromMinutes(5);

    private static readonly TimeSpan HotFor = TimeSpan.FromHours(6);

    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(200);

    private readonly ClipHistoryService history;
    private readonly AgentPromptSource source;
    private readonly TimeProvider time;

    private readonly object gate = new();

    private readonly HashSet<string> dirty = new(StringComparer.OrdinalIgnoreCase);

    private readonly List<(long Pass, TaskCompletionSource Done)> waiters = [];

    private readonly Dictionary<string, FileTrack> tracks = new(StringComparer.OrdinalIgnoreCase);

    private readonly AutoResetEvent wake = new(false);

    /// <summary>Never disposed: a call that waits on it while the app ends must still wake up.</summary>
    private readonly SemaphoreSlim toggling = new(1, 1);

    private readonly List<FileSystemWatcher> watchers = [];
    private bool reconcileRequested;
    private bool hotRequested;
    private long requestedPass;
    private long completedPass;
    private Thread? worker;
    private CancellationTokenSource? stop;
    private Timer? hotTimer;
    private Timer? reconcileTimer;
    private bool importing;
    private bool disposed;

    public AgentPromptsIntegration(ClipHistoryService history, AgentPromptSource source, TimeProvider? time = null)
    {
        this.history = history;
        this.source = source;
        this.time = time ?? TimeProvider.System;
    }

    /// <summary>Off in tests: reading then takes five times as long on a busy PC.</summary>
    public bool LowPriority { get; init; } = true;

    public PromptAgent Agent => source.Agent;

    public string Root => source.Root;

    public bool IsRunning => worker is not null;

    public bool HasData() => source.HasData();

    public async Task SetEnabledAsync(bool enabled)
    {
        if (disposed)
        {
            return;
        }

        await toggling.WaitAsync();
        try
        {
            if (disposed)
            {
                return; // disposed while this call waited: DisposeAsync stopped everything already
            }

            if (enabled && worker is null)
            {
                Start();
            }
            else if (!enabled && worker is not null)
            {
                await StopAsync();
                AppLog.Info($"{PromptAgents.NameOf(Agent)} prompts: reading stopped (the stored prompts stay).");
            }
        }
        finally
        {
            toggling.Release();
        }
    }

    /// <summary>Waits at most <c>maxWait</c>, so that a slow disk never holds up the panel.</summary>
    public async Task CatchUpAsync(TimeSpan maxWait)
    {
        Task done;
        lock (gate)
        {
            if (worker is null)
            {
                return;
            }

            hotRequested = true;
            var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Add((++requestedPass, completion));
            done = completion.Task;
        }

        wake.Set();
        try
        {
            await done.WaitAsync(maxWait);
        }
        catch (TimeoutException)
        {
            // Still reading (a first import): the tab shows what is stored so far and reloads when prompts are added.
        }
    }

    private void RequestReconcile()
    {
        lock (gate)
        {
            reconcileRequested = true;
            requestedPass++;
        }

        wake.Set();
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        await StopAsync();
        wake.Dispose();
    }

    private void Start()
    {
        stop = new CancellationTokenSource();
        lock (gate)
        {
            reconcileRequested = true;
            requestedPass++;
        }

        EnsureWatchers();
        hotTimer = new Timer(_ => RequestHot(), null, HotPollInterval, HotPollInterval);
        reconcileTimer = new Timer(_ => RequestReconcile(), null, ReconcileInterval, ReconcileInterval);
        var token = stop.Token;
        worker = new Thread(() => Run(token))
        {
            IsBackground = true,
            Name = $"{PromptAgents.NameOf(Agent)} prompts",
        };
        worker.Start();

        // The first pass was requested above; without this signal it would wait for the first poll tick.
        wake.Set();
        AppLog.Info($"{PromptAgents.NameOf(Agent)} prompts: reading started.");
    }

    private async Task StopAsync()
    {
        var thread = worker;
        if (thread is null)
        {
            return;
        }

        stop?.Cancel();
        wake.Set();
        if (hotTimer is not null)
        {
            await hotTimer.DisposeAsync();
        }

        if (reconcileTimer is not null)
        {
            await reconcileTimer.DisposeAsync();
        }

        hotTimer = reconcileTimer = null;
        lock (gate)
        {
            foreach (var watcher in watchers)
            {
                watcher.Dispose();
            }

            watchers.Clear();
        }

        // The worker may be waiting on the history worker (a slice being stored): give it time, on the pool.
        await Task.Run(() => thread.Join(TimeSpan.FromSeconds(10)));
        worker = null;
        stop?.Dispose();
        stop = null;
        importing = false;
        ReleaseWaiters(long.MaxValue);
    }

    private void RequestHot()
    {
        lock (gate)
        {
            hotRequested = true;
            requestedPass++;
        }

        wake.Set();
    }

    /// <summary>Blocks: it has a thread of its own.</summary>
    private void Run(CancellationToken token)
    {
        bool background = LowPriority && NativeMethods.SetThreadPriority(NativeMethods.GetCurrentThread(), NativeMethods.THREAD_MODE_BACKGROUND_BEGIN);
        try
        {
            LoadTracks();
            while (!token.IsCancellationRequested)
            {
                WaitHandle.WaitAny([wake, token.WaitHandle]);
                if (token.IsCancellationRequested)
                {
                    break;
                }

                // Let an agent's burst of notifications settle into one pass.
                if (token.WaitHandle.WaitOne(Debounce))
                {
                    break;
                }

                bool reconcile, hot;
                long pass;
                List<string> paths;
                lock (gate)
                {
                    (reconcile, hot, pass) = (reconcileRequested, hotRequested, requestedPass);
                    reconcileRequested = hotRequested = false;
                    paths = [.. dirty];
                    dirty.Clear();
                }

                RunPass(reconcile, hot, paths, token);
                ReleaseWaiters(pass);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // Stopping.
        }
        catch (Exception ex)
        {
            // Never seen; logged so a broken archive shows in the log instead of silently stopping.
            AppLog.Error($"{PromptAgents.NameOf(Agent)} prompts: the reader stopped.", ex);
        }
        finally
        {
            if (background)
            {
                NativeMethods.SetThreadPriority(NativeMethods.GetCurrentThread(), NativeMethods.THREAD_MODE_BACKGROUND_END);
            }
        }
    }

    private void RunPass(bool reconcile, bool hot, List<string> paths, CancellationToken token)
    {
        if (reconcile)
        {
            Reconcile(token);
            return;
        }

        // Watcher paths are verified (a rename can be anything); a polled file only needs the cheap length check.
        var files = new Dictionary<string, (AgentFile File, bool Verify)>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (source.Classify(path) is { } file)
            {
                files[file.Key] = (file, true);
            }
        }

        if (hot)
        {
            foreach (var file in HotFiles())
            {
                files.TryAdd(file.Key, (file, false));
            }
        }

        foreach (var (file, verify) in files.Values)
        {
            token.ThrowIfCancellationRequested();
            ProcessSafely(file, verify, token);
        }
    }

    /// <summary>Prompts found by the first import count as old: they are stored even while recording is paused.</summary>
    private void Reconcile(CancellationToken token)
    {
        EnsureWatchers();
        List<AgentFile> files;
        try
        {
            files = [.. source.EnumerateFiles()];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"{PromptAgents.NameOf(Agent)} prompts: listing the agent's folder failed ({ex.GetType().Name}).");
            return;
        }

        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            ProcessSafely(file, verify: true, token);
        }

        if (importing)
        {
            history.SetStateValueAsync(PromptArchiveState.ImportedStateName(Agent), PromptArchiveState.FormatImported(time.GetUtcNow())).GetAwaiter().GetResult();
            importing = false;
            AppLog.Info($"{PromptAgents.NameOf(Agent)} prompts: read for the first time, from {files.Count:N0} files.");
        }
    }

    private IEnumerable<AgentFile> HotFiles()
    {
        var since = time.GetUtcNow() - HotFor;
        foreach (var track in tracks.Values)
        {
            if (track.Thread is { IsUserThread: false })
            {
                continue;
            }

            if (track.Kind != PromptSourceKind.CodexRollout || track.LastGrowthUtc >= since || track.Checkpoint.LastWriteUtc >= since || track.Thread?.StartedUtc >= since)
            {
                yield return new AgentFile(track.Path, track.Kind, track.Key, track.Path.EndsWith(CodexSessions.CompressedSuffix, StringComparison.OrdinalIgnoreCase));
            }
        }
    }

    /// <summary>One file that cannot be read must not stop the others.</summary>
    private void ProcessSafely(AgentFile file, bool verify, CancellationToken token)
    {
        try
        {
            ProcessFile(file, verify, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            // Moved (archived, compressed) or deleted meanwhile: its new name arrives as its own event or in the next pass.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or ZstdException)
        {
            AppLog.Warn($"{PromptAgents.NameOf(Agent)} prompts: reading a {file.Kind} file failed ({ex.GetType().Name}: {ex.Message}); it is read again at its next change.");
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or InvalidOperationException)
        {
            // Storing failed (or the history is shutting down): the checkpoint did not move, so the read is repeated.
            AppLog.Warn($"{PromptAgents.NameOf(Agent)} prompts: storing what a {file.Kind} file holds failed ({ex.GetType().Name}).");
        }
    }

    private void ProcessFile(AgentFile file, bool verify, CancellationToken token)
    {
        tracks.TryGetValue(file.Key, out var track);

        // The file is closed again before anything is stored: Windows lets nobody replace a file that is open, and Claude Code
        // replaces its history now and then.
        if (Read(file, verify, track, token) is { } read)
        {
            Store(file, track, read);
        }
    }

    private FileRead? Read(AgentFile file, bool verify, FileTrack? track, CancellationToken token)
    {
        using var stream = PromptFileAccess.WithLockRetries(() => PromptFileAccess.OpenShared(file.Path), token);
        var state = PromptFileAccess.StateOf(stream);
        bool samePath = track is not null && string.Equals(track.Path, file.Path, StringComparison.OrdinalIgnoreCase);
        bool looksSame = samePath && track!.Checkpoint.Length == state.Length && track.Checkpoint.FileId == state.FileId;
        if (track?.Thread is { IsUserThread: false } excluded)
        {
            return looksSame ? null : new FileRead(state, excluded, null, []);
        }

        if (looksSame && !verify)
        {
            return null;
        }

        var content = PromptFileAccess.ContentOf(stream, file.Compressed);
        try
        {
            var thread = track?.Thread;
            if (file.Kind == PromptSourceKind.CodexRollout && thread is null)
            {
                thread = CodexSessions.ReadThread(PromptFileAccess.ReadFirstLine(content), Path.GetFileName(file.Path));
                if (!thread.IsUserThread)
                {
                    return new FileRead(state, thread, null, []);
                }

                // The reader below seeks in a plain file by itself; a compressed one has to start over.
                if (file.Compressed)
                {
                    content.Dispose();
                    stream.Seek(0, SeekOrigin.Begin);
                    content = PromptFileAccess.ContentOf(stream, compressed: true);
                }
            }

            var prompts = new List<AgentPrompt>();
            var lines = JsonlTail.Read(content, state, track?.Checkpoint, line =>
            {
                if (source.ParseLine(file, line, thread) is { } prompt)
                {
                    prompts.Add(prompt);
                }
            }, token);
            return lines.Change == TailChange.Unchanged && samePath && lines.Checkpoint.Length == track!.Checkpoint.Length
                ? null
                : new FileRead(state, thread, lines, prompts);
        }
        finally
        {
            if (!ReferenceEquals(content, stream))
            {
                content.Dispose();
            }
        }
    }

    private void Store(AgentFile file, FileTrack? track, FileRead read)
    {
        // Of a thread that is not the user's, only the size is followed.
        var (state, thread, lines, prompts) = read;
        var checkpoint = lines?.Checkpoint ?? new TailCheckpoint { Offset = state.Length, Length = state.Length, LastWriteUtc = state.LastWriteUtc, FileId = state.FileId };
        var stored = history.IngestPromptsAsync(new PromptBatch
        {
            Agent = Agent,
            Kind = file.Kind,
            FileKey = file.Key,
            Path = file.Path,
            Checkpoint = checkpoint,
            Prompts = prompts,
            IsImport = lines is not null && importing,
            RewrittenAfterUtc = lines is { IsReset: true } ? track?.Checkpoint.HighWaterUtc : null,
            SkipPrompts = lines is null,
            Thread = thread,
        }).GetAwaiter().GetResult();

        var newest = prompts.Count > 0 ? prompts.Max(prompt => prompt.SentUtc) : (DateTimeOffset?)null;
        if (newest is { } sent && (checkpoint.HighWaterUtc is not { } known || sent > known))
        {
            checkpoint = checkpoint with { HighWaterUtc = sent };
        }

        tracks[file.Key] = new FileTrack(
            file.Key, file.Kind, file.Path, checkpoint, thread, lines is { BytesRead: > 0 } ? time.GetUtcNow() : lines is null ? null : track?.LastGrowthUtc);
        if (lines is { IsReset: true })
        {
            AppLog.Info($"{PromptAgents.NameOf(Agent)} prompts: a {file.Kind} file was {lines.Change.ToString().ToLowerInvariant()} and read again from its start ({stored.Added:N0} new, {stored.Merged + stored.Skipped:N0} known).");
        }
    }

    private void LoadTracks()
    {
        tracks.Clear();
        foreach (var file in history.GetPromptFilesAsync(Agent).GetAwaiter().GetResult())
        {
            tracks[file.FileKey] = new FileTrack(file.FileKey, file.Kind, file.Path, file.Checkpoint, file.Thread, null);
        }

        importing = history.GetStateValueAsync(PromptArchiveState.ImportedStateName(Agent)).GetAwaiter().GetResult() is null;
    }

    private void EnsureWatchers()
    {
        lock (gate)
        {
            if (stop is null || stop.IsCancellationRequested)
            {
                return;
            }

            foreach (var watch in source.Watches)
            {
                if (!Directory.Exists(watch.Folder)
                    || watchers.Any(w => string.Equals(w.Path, watch.Folder, StringComparison.OrdinalIgnoreCase) && w.IncludeSubdirectories == watch.Recursive))
                {
                    continue;
                }

                try
                {
                    var watcher = new FileSystemWatcher(watch.Folder, watch.Filter)
                    {
                        IncludeSubdirectories = watch.Recursive,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.CreationTime,

                        // A burst of new session files and their writes fits; an overflow is answered with a reconcile.
                        InternalBufferSize = 64 * 1024,
                    };
                    watcher.Changed += OnFileEvent;
                    watcher.Created += OnFileEvent;
                    watcher.Renamed += OnRenamed;
                    watcher.Error += (_, e) =>
                    {
                        AppLog.Warn($"{PromptAgents.NameOf(Agent)} prompts: a folder watcher lost events ({e.GetException().GetType().Name}); checking every file.");
                        if (e.EndsTheWatch())
                        {
                            lock (gate)
                            {
                                watchers.Remove(watcher);
                            }

                            watcher.Dispose();
                        }

                        RequestReconcile();
                    };
                    watcher.EnableRaisingEvents = true;
                    watchers.Add(watcher);
                }
                catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException)
                {
                    // The folder vanished between the check and the watch, or cannot be watched: the polls still cover it.
                    AppLog.Warn($"{PromptAgents.NameOf(Agent)} prompts: watching a folder failed ({ex.GetType().Name}).");
                }
            }
        }
    }

    private void OnFileEvent(object sender, FileSystemEventArgs e) => QueuePath(e.FullPath);

    private void OnRenamed(object sender, RenamedEventArgs e) => QueuePath(e.FullPath);

    private void QueuePath(string path)
    {
        lock (gate)
        {
            dirty.Add(path);
            requestedPass++;
        }

        wake.Set();
    }

    private void ReleaseWaiters(long pass)
    {
        List<TaskCompletionSource> done;
        lock (gate)
        {
            completedPass = Math.Max(completedPass, pass);
            done = [.. waiters.Where(w => w.Pass <= completedPass).Select(w => w.Done)];
            waiters.RemoveAll(w => w.Pass <= completedPass);
        }

        foreach (var completion in done)
        {
            completion.TrySetResult();
        }
    }

    private sealed record FileRead(TailFileState State, CodexThread? Thread, TailReadResult? Lines, List<AgentPrompt> Prompts);

    private sealed record FileTrack(string Key, PromptSourceKind Kind, string Path, TailCheckpoint Checkpoint, CodexThread? Thread, DateTimeOffset? LastGrowthUtc);
}
