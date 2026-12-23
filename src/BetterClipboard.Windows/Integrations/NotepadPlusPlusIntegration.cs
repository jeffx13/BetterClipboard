using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Documents;
using BetterClipboard.Core.NotepadPlusPlus;
using BetterClipboard.Core.Services;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Integrations;

/// <summary>Keeps the texts of Notepad++'s unsaved tabs and the paths of the files opened in it.</summary>
public sealed class NotepadPlusPlusIntegration : IAsyncDisposable, INotepadPlusPlusTabTarget
{
    public const string ImportedStateName = "notepadpp.tabs.imported";

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(5);

    private readonly ClipHistoryService history;
    private readonly Func<long> maxItemBytes;
    private readonly Func<string?, NotepadPlusPlusLocation> locate;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource shutdown = new();
    private volatile NotepadPlusPlusLocation location = NotepadPlusPlusLocation.None;
    private NotepadPlusPlusTabWatcher? tabWatcher;
    private NotepadPlusPlusFileWatcher? fileWatcher;
    private readonly Timer periodicRefresh;
    private bool tabsEnabled;
    private bool filesEnabled;
    private bool disposed;

    /// <param name="locate">Gets where it was found before.</param>
    public NotepadPlusPlusIntegration(ClipHistoryService history, Func<long> maxItemBytes, Func<string?, NotepadPlusPlusLocation>? locate = null)
    {
        this.history = history;
        this.maxItemBytes = maxItemBytes;
        this.locate = locate ?? NotepadPlusPlusLocator.Locate;
        periodicRefresh = new Timer(_ => _ = RefreshAsync(), null, RefreshInterval, RefreshInterval);
    }

    public NotepadPlusPlusLocation Location => location;

    public async Task SetEnabledAsync(bool keepTabs, bool recordFiles)
    {
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed)
            {
                return;
            }

            bool tabsTurnedOff = tabsEnabled && !keepTabs;
            tabsEnabled = keepTabs;
            filesEnabled = recordFiles;
            await ApplyAsync().ConfigureAwait(false);
            if (tabsTurnedOff)
            {
                await ForgetTabsAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Failures are logged, never thrown.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            await gate.WaitAsync(shutdown.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        try
        {
            if (!disposed)
            {
                await ApplyAsync().ConfigureAwait(false);
                if (fileWatcher is { } files)
                {
                    await files.ScanNowAsync().ConfigureAwait(false);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Refreshing the Notepad++ integration failed ({ex.GetType().Name}: {ex.Message}).");
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        shutdown.Cancel();
        await gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            await periodicRefresh.DisposeAsync().ConfigureAwait(false);
            StopTabs();
            StopFiles();
        }
        finally
        {
            gate.Release();
        }
    }

    async Task INotepadPlusPlusTabTarget.RecordAsync(IReadOnlyList<NotepadPlusPlusTabVersion> versions, bool isImport)
    {
        var executable = location.ExecutablePath;
        var documents = versions
            .Select(v => new TrackedDocument(NotepadPlusPlusSources.DocumentScope, v.Key, v.TabName, NotepadPlusPlusSources.TabCapture(v.Text, v.TabName, v.WrittenUtc, executable)))
            .ToList();
        var outcomes = await history.RecordDocumentsAsync(documents, isImport).ConfigureAwait(false);
        AppLog.Info($"Notepad++: read {documents.Count} unsaved tabs, {outcomes.Count(o => o.Kind is TrackedDocumentOutcomeKind.Created or TrackedDocumentOutcomeKind.Updated or TrackedDocumentOutcomeKind.NewCopy)} of them new or changed.");
    }

    Task INotepadPlusPlusTabTarget.RenameAsync(string oldKey, string newKey, string newTitle) =>
        history.RenameDocumentAsync(NotepadPlusPlusSources.DocumentScope, oldKey, newKey, newTitle);

    Task INotepadPlusPlusTabTarget.ForgetAsync(IReadOnlyCollection<string> keys) =>
        history.RemoveDocumentsAsync(NotepadPlusPlusSources.DocumentScope, keys);

    private async Task ApplyAsync()
    {
        var previous = location;
        var current = location = await Task.Run(() =>
            LastPlace.LocateAsync(history, "notepadpp.executable", locate, found => found.ExecutablePath)).ConfigureAwait(false);
        if (tabsEnabled && current.DataFolders.Count > 0)
        {
            if (tabWatcher is null || !current.DataFolders.ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(previous.DataFolders))
            {
                StopTabs();
                await StartTabsAsync(current).ConfigureAwait(false);
            }
        }
        else
        {
            StopTabs();
        }

        if (!filesEnabled)
        {
            StopFiles();
        }
        else if (fileWatcher is null)
        {
            fileWatcher = new NotepadPlusPlusFileWatcher(RecordOpenedFileAsync);
            fileWatcher.Start();
        }
    }

    private async Task StartTabsAsync(NotepadPlusPlusLocation current)
    {
        tabWatcher = new NotepadPlusPlusTabWatcher(current.DataFolders, this, maxItemBytes, (int)GetACP(), TimeProvider.System, NotepadPlusPlusTiming.Default);
        bool imported = await IsImportedAsync().ConfigureAwait(false);
        try
        {
            await tabWatcher.StartAsync(isImport: !imported).ConfigureAwait(false);
            if (!imported)
            {
                await history.SetStateValueAsync(ImportedStateName, "1").ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The watch keeps running; a failed first read is caught up by the next start.
            AppLog.Warn($"Reading Notepad++'s tabs failed ({ex.GetType().Name}: {ex.Message}).");
        }
    }

    private void StopTabs()
    {
        tabWatcher?.Dispose();
        tabWatcher = null;
    }

    private void StopFiles()
    {
        fileWatcher?.Dispose();
        fileWatcher = null;
    }

    private async Task ForgetTabsAsync()
    {
        try
        {
            await history.RemoveDocumentsAsync(NotepadPlusPlusSources.DocumentScope, null).ConfigureAwait(false);
            await history.SetStateValueAsync(ImportedStateName, string.Empty).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Forgetting Notepad++'s tabs failed ({ex.GetType().Name}).");
        }
    }

    private async Task<bool> IsImportedAsync()
    {
        try
        {
            return !string.IsNullOrEmpty(await history.GetStateValueAsync(ImportedStateName).ConfigureAwait(false));
        }
        catch (Exception ex)
        {
            // As if imported: catching up stores only what changed.
            AppLog.Warn($"Reading the Notepad++ import marker failed ({ex.GetType().Name}).");
            return true;
        }
    }

    private Task RecordOpenedFileAsync(string path, string executable, DateTimeOffset when) =>
        history.AddAsync(NotepadPlusPlusSources.FileCapture(path, when, executable));

}

public sealed record NotepadPlusPlusTiming(TimeSpan QuietTime, TimeSpan MaxDelay, TimeSpan Tick)
{
    public static NotepadPlusPlusTiming Default { get; } = new(TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromSeconds(5));
}
