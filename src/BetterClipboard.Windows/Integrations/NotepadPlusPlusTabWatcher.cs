using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.NotepadPlusPlus;

namespace BetterClipboard.Windows.Integrations;

public sealed record NotepadPlusPlusTabVersion(string Key, string TabName, string Text, DateTimeOffset WrittenUtc);

public interface INotepadPlusPlusTabTarget
{
    Task RecordAsync(IReadOnlyList<NotepadPlusPlusTabVersion> versions, bool isImport);

    Task RenameAsync(string oldKey, string newKey, string newTitle);

    Task ForgetAsync(IReadOnlyCollection<string> keys);
}

/// <summary>
/// Reads Notepad++'s unsaved tabs from its session file and backups, each once it has rested for a while instead of at every save.
/// Files are opened so that Notepad++ can write, replace and delete them at any time.
/// </summary>
public sealed class NotepadPlusPlusTabWatcher : IDisposable
{
    private const int SliceSize = 50;

    private readonly IReadOnlyList<string> dataFolders;
    private readonly INotepadPlusPlusTabTarget target;
    private readonly Func<long> maxBytes;
    private readonly int ansiCodePage;
    private readonly TimeProvider time;
    private readonly NotepadPlusPlusTiming timing;
    private readonly Lock gate = new();
    private readonly SemaphoreSlim serial = new(1, 1);
    private readonly CancellationTokenSource shutdown = new();
    private readonly List<FileSystemWatcher> watchers = [];
    private readonly Dictionary<string, TabInfo> tabs = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTimeOffset First, DateTimeOffset Last)> pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> watchedBackupFolders = new(StringComparer.OrdinalIgnoreCase);
    private ITimer? timer;
    private bool sessionDirty;
    private bool disposed;

    public NotepadPlusPlusTabWatcher(IReadOnlyList<string> dataFolders, INotepadPlusPlusTabTarget target, Func<long> maxBytes, int ansiCodePage,
        TimeProvider time, NotepadPlusPlusTiming timing)
    {
        this.dataFolders = dataFolders;
        this.target = target;
        this.maxBytes = maxBytes;
        this.ansiCodePage = ansiCodePage;
        this.time = time;
        this.timing = timing;
    }

    internal int PendingCount
    {
        get
        {
            lock (gate)
            {
                return pending.Count;
            }
        }
    }

    public async Task StartAsync(bool isImport)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        lock (gate)
        {
            foreach (var folder in dataFolders.Where(Directory.Exists))
            {
                watchers.Add(Watch(folder, "session.xml"));
            }
        }

        // Watch before reading: a change in between is then marked and read later rather than lost.
        await ReloadSessionAsync().ConfigureAwait(false);
        await ReadAllAsync(isImport).ConfigureAwait(false);
        timer = time.CreateTimer(_ => _ = ProcessDueAsync(), null, timing.Tick, timing.Tick);
    }

    public async Task ProcessDueAsync()
    {
        if (disposed)
        {
            return;
        }

        try
        {
            await serial.WaitAsync(shutdown.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            bool reload;
            lock (gate)
            {
                reload = sessionDirty;
                sessionDirty = false;
            }

            if (reload)
            {
                await ReloadSessionCoreAsync().ConfigureAwait(false);
            }

            var now = time.GetUtcNow();
            List<(string Key, TabInfo Tab)> due;
            lock (gate)
            {
                due = pending
                    .Where(p => now - p.Value.Last >= timing.QuietTime || now - p.Value.First >= timing.MaxDelay)
                    .Where(p => tabs.ContainsKey(p.Key))
                    .Select(p => (p.Key, tabs[p.Key]))
                    .ToList();
            }

            var versions = new List<NotepadPlusPlusTabVersion>();
            foreach (var (key, tab) in due)
            {
                if (TryRead(key, tab) is { } version)
                {
                    versions.Add(version);
                    lock (gate)
                    {
                        pending.Remove(key);
                    }
                }
            }

            foreach (var slice in versions.Chunk(SliceSize))
            {
                await target.RecordAsync(slice, isImport: false).ConfigureAwait(false);
            }

        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Content-free: never a tab's name or text.
            AppLog.Warn($"Reading Notepad++'s tabs failed ({ex.GetType().Name}: {ex.Message}).");
        }
        finally
        {
            serial.Release();
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        shutdown.Cancel();
        timer?.Dispose();
        lock (gate)
        {
            foreach (var watcher in watchers)
            {
                watcher.Dispose();
            }

            watchers.Clear();
        }
    }

    private async Task ReadAllAsync(bool isImport)
    {
        List<(string Key, TabInfo Tab)> all;
        lock (gate)
        {
            all = tabs.Select(t => (t.Key, t.Value)).ToList();
        }

        var versions = new List<NotepadPlusPlusTabVersion>();
        foreach (var (key, tab) in all)
        {
            if (TryRead(key, tab) is { } version)
            {
                versions.Add(version);
            }
            else
            {
                // Busy or changing right now: read it once it rests.
                Mark(key);
            }
        }

        foreach (var slice in versions.Chunk(SliceSize))
        {
            await target.RecordAsync(slice, isImport).ConfigureAwait(false);
        }

    }

    private async Task ReloadSessionAsync()
    {
        await serial.WaitAsync(shutdown.Token).ConfigureAwait(false);
        try
        {
            await ReloadSessionCoreAsync().ConfigureAwait(false);
        }
        finally
        {
            serial.Release();
        }
    }

    /// <summary>A half-written session leaves the tabs as they were.</summary>
    private async Task ReloadSessionCoreAsync()
    {
        var found = new Dictionary<string, TabInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in dataFolders)
        {
            var path = Path.Combine(folder, "session.xml");
            IReadOnlyList<NotepadPlusPlusTab> unsaved;
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                unsaved = NotepadPlusPlusFiles.UnsavedTabs(stream);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                // Missing, being written, or locked: keep what was known; the next change of the file reads it again.
                lock (gate)
                {
                    foreach (var (key, tab) in tabs)
                    {
                        if (tab.Folder.Equals(folder, StringComparison.OrdinalIgnoreCase))
                        {
                            found[key] = tab;
                        }
                    }
                }

                continue;
            }

            foreach (var tab in unsaved)
            {
                found[Path.GetFullPath(tab.BackupPath)] = new TabInfo(folder, tab.Name, tab.Encoding);
            }
        }

        List<(string Old, string New, string Name)> renames = [];
        List<string> gone;
        List<string> added;
        lock (gate)
        {
            // A rename that happened while nobody watched: one vanished key and one new key with the same stamp and folder.
            var vanished = tabs.Keys.Where(k => !found.ContainsKey(k)).ToList();
            added = found.Keys.Where(k => !tabs.ContainsKey(k)).ToList();
            foreach (var newKey in added.ToList())
            {
                var candidates = vanished.Where(old => SameStampAndFolder(old, newKey)).ToList();
                if (candidates.Count == 1)
                {
                    renames.Add((candidates[0], newKey, found[newKey].Name));
                    vanished.Remove(candidates[0]);
                    added.Remove(newKey);
                }
            }

            gone = vanished;
            tabs.Clear();
            foreach (var (key, tab) in found)
            {
                tabs[key] = tab;
            }

            foreach (var key in gone)
            {
                pending.Remove(key);
            }

            foreach (var folder in found.Keys.Select(Path.GetDirectoryName).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!disposed && Directory.Exists(folder) && watchedBackupFolders.Add(folder))
                {
                    watchers.Add(Watch(folder, "*"));
                }
            }
        }

        foreach (var (oldKey, newKey, name) in renames)
        {
            await target.RenameAsync(oldKey, newKey, name).ConfigureAwait(false);
        }

        if (gone.Count > 0)
        {
            await target.ForgetAsync(gone).ConfigureAwait(false);
        }

        foreach (var key in added)
        {
            // A tab new since the last look: read once it rests (it is being written, most likely).
            Mark(key);
        }
    }

    /// <summary>Null when it cannot be read right now.</summary>
    private NotepadPlusPlusTabVersion? TryRead(string key, TabInfo tab)
    {
        try
        {
            var before = new FileInfo(key);
            if (!before.Exists || before.Length > maxBytes())
            {
                return null;
            }

            byte[] bytes;
            using (var stream = new FileStream(key, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
            }

            var after = new FileInfo(key);
            if (after.Length != before.Length || after.LastWriteTimeUtc != before.LastWriteTimeUtc)
            {
                // Notepad++ wrote while it was read (only older versions write in place): read it again later.
                return null;
            }

            var text = NotepadPlusPlusBackup.DecodeText(bytes, tab.Encoding, ansiCodePage);
            return new NotepadPlusPlusTabVersion(key, tab.Name, text, new DateTimeOffset(after.LastWriteTimeUtc, TimeSpan.Zero));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private FileSystemWatcher Watch(string folder, string filter)
    {
        var watcher = new FileSystemWatcher(folder, filter)
        {
            IncludeSubdirectories = false,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
        };
        watcher.Changed += OnChanged;
        watcher.Created += OnChanged;
        watcher.Deleted += OnChanged;
        watcher.Renamed += OnRenamed;
        watcher.Error += (_, e) =>
        {
            if (e.EndsTheWatch())
            {
                lock (gate)
                {
                    watchers.Remove(watcher);
                    watchedBackupFolders.Remove(folder);
                }

                watcher.Dispose();
            }

            MarkEverything();
        };
        watcher.EnableRaisingEvents = true;
        return watcher;
    }

    private void OnChanged(object sender, FileSystemEventArgs e)
    {
        if (string.Equals(e.Name, "session.xml", StringComparison.OrdinalIgnoreCase))
        {
            lock (gate)
            {
                sessionDirty = true;
            }

            return;
        }

        if (e.Name is null || e.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) || !NotepadPlusPlusBackup.TryParseName(e.Name, out _, out _))
        {
            // Notepad++'s temporary file before its swap, or not a backup at all.
            return;
        }

        var key = Path.GetFullPath(e.FullPath);
        bool known;
        lock (gate)
        {
            known = tabs.ContainsKey(key);
            if (!known)
            {
                // A backup the session does not name yet: Notepad++ rewrites the session right after creating one.
                sessionDirty = true;
            }
        }

        if (e.ChangeType != WatcherChangeTypes.Deleted)
        {
            Mark(key);
        }
    }

    private void OnRenamed(object sender, RenamedEventArgs e)
    {
        if (e.Name is null || !NotepadPlusPlusBackup.TryParseName(e.Name, out var newName, out _))
        {
            // Renamed onto the backup from the temporary file (Notepad++'s swap) or into something else: a change of the target.
            OnChanged(sender, new FileSystemEventArgs(WatcherChangeTypes.Changed, Path.GetDirectoryName(e.FullPath) ?? string.Empty, e.Name));
            return;
        }

        var oldKey = Path.GetFullPath(e.OldFullPath);
        var newKey = Path.GetFullPath(e.FullPath);
        TabInfo? moved = null;
        lock (gate)
        {
            if (tabs.Remove(oldKey, out var tab))
            {
                moved = tab with { Name = newName };
                tabs[newKey] = moved;
                if (pending.Remove(oldKey, out var marks))
                {
                    pending[newKey] = marks;
                }
            }
            else
            {
                sessionDirty = true;
            }
        }

        if (moved is not null)
        {
            _ = RenameAsync(oldKey, newKey, newName);
        }
        else
        {
            Mark(newKey);
        }
    }

    private async Task RenameAsync(string oldKey, string newKey, string name)
    {
        try
        {
            await target.RenameAsync(oldKey, newKey, name).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Following a renamed Notepad++ tab failed ({ex.GetType().Name}).");
        }
    }

    private void Mark(string key)
    {
        var now = time.GetUtcNow();
        lock (gate)
        {
            pending[key] = pending.TryGetValue(key, out var marks) ? (marks.First, now) : (now, now);
        }
    }

    /// <summary>Announcements were lost, so everything counts as changed.</summary>
    private void MarkEverything()
    {
        List<string> keys;
        lock (gate)
        {
            sessionDirty = true;
            keys = [.. tabs.Keys];
        }

        foreach (var key in keys)
        {
            Mark(key);
        }
    }

    private static bool SameStampAndFolder(string a, string b) =>
        string.Equals(Path.GetDirectoryName(a), Path.GetDirectoryName(b), StringComparison.OrdinalIgnoreCase)
        && NotepadPlusPlusBackup.TryParseName(Path.GetFileName(a), out _, out var stampA)
        && NotepadPlusPlusBackup.TryParseName(Path.GetFileName(b), out _, out var stampB)
        && stampA == stampB;

    /// <param name="Encoding">-1 for Unicode, else a code page.</param>
    private sealed record TabInfo(string Folder, string Name, int Encoding);
}
