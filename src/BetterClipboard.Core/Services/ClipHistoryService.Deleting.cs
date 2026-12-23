using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Everything;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Shells;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Services;

/// <summary>Deleting, forgetting and the limits. Screenshots that a tool saved as files go to the Recycle Bin with their entries.</summary>
public sealed partial class ClipHistoryService
{
    private HistoryBudgetWarnings? budgetWarnings;

    public event EventHandler? ForgottenChanged;

    /// <summary>The history is nearly as large as it may be, or is and lost its oldest entries.</summary>
    public event EventHandler<HistoryBudgetWarning>? BudgetWarning;

    /// <summary>So many screenshot files could not be moved to the Recycle Bin.</summary>
    public event EventHandler<int>? RecyclingFailed;

    /// <summary>Null leaves files alone.</summary>
    public IFileRecycler? FileRecycler { get; set; }

    /// <returns>The entries that were there.</returns>
    public async Task<IReadOnlyList<long>> DeleteAsync(IReadOnlyList<long> ids, bool recycleFiles = true)
    {
        var (deleted, files) = await EnqueueAsync(() =>
        {
            var files = recycleFiles ? ScreenshotsOf(ids) : [];
            var deleted = store.DeleteMany(ids, time.GetUtcNow());
            RaiseDeleted(deleted);
            return (deleted, files);
        }).ConfigureAwait(false);
        await RecycleAsync(files).ConfigureAwait(false);
        return deleted;
    }

    /// <summary>
    /// Takes entries off every list; <see cref="DeletePendingAsync"/> deletes them, unless they are used, edited, titled, pinned or
    /// grouped before, or brought back. That is stored: if the app ends meanwhile, its next start deletes them.
    /// </summary>
    /// <param name="batch">What is deleted or brought back together.</param>
    public Task DeleteLaterAsync(IReadOnlyList<long> ids, long batch) => EnqueueAsync(() => store.DeleteLater(ids, batch));

    /// <summary>The same for everything that is neither pinned nor in a group.</summary>
    /// <returns>How many entries went off the lists.</returns>
    public Task<int> ClearLaterAsync(long batch) => EnqueueAsync(() => store.ClearLater(batch, time.GetUtcNow()));

    public Task BringBackAsync(long batch) => EnqueueAsync(() => store.BringBack(batch));

    /// <param name="batch">Null for all there are, which at the start are those of the last run.</param>
    public async Task DeletePendingAsync(long? batch = null)
    {
        var files = await EnqueueAsync(() =>
        {
            var files = ScreenshotsIn(() => store.GetPendingWithFile(batch));
            RaiseDeleted(store.DeletePending(batch, time.GetUtcNow()));
            return files;
        }).ConfigureAwait(false);
        await RecycleAsync(files).ConfigureAwait(false);
    }

    /// <summary>Deletes everything, or everything that is neither pinned nor in a group.</summary>
    public async Task<int> ClearAsync(bool includePinned)
    {
        var (removed, files) = await EnqueueAsync(() =>
        {
            var files = ScreenshotsOf(null).Where(entry => IsCleared(entry, includePinned)).ToList();
            int removed = store.Clear(includePinned, time.GetUtcNow());
            Raise(ClipChangeKind.Reset);
            return (removed, files);
        }).ConfigureAwait(false);
        await RecycleAsync(files).ConfigureAwait(false);
        return removed;
    }

    /// <summary>How many files clearing the history would move to the Recycle Bin.</summary>
    public Task<int> CountScreenshotFilesAsync(bool includePinned) => Task.Run(() =>
    {
        var (cleared, staying) = (new List<ClipEntry>(), new List<ClipEntry>());
        foreach (var entry in ScreenshotsOf(null))
        {
            (IsCleared(entry, includePinned) ? cleared : staying).Add(entry);
        }

        return Recyclable(cleared, staying.Select(entry => entry.File!.Path).ToHashSet(StringComparer.OrdinalIgnoreCase)).Count;
    });

    /// <summary>Deletes the entry and everything with the same text, and never keeps that content again.</summary>
    public async Task<ForgetResult?> ForgetAsync(long id, bool recycleFiles = true)
    {
        var (result, files) = await EnqueueAsync(() =>
        {
            var files = recycleFiles ? ScreenshotsOf([id]) : [];
            return (RaiseForgotten(store.Forget(id, time.GetUtcNow())), files);
        }).ConfigureAwait(false);
        await RecycleAsync(files).ConfigureAwait(false);
        return result;
    }

    public Task ForgetFilesAsync(IReadOnlyList<string> paths, string? sourceAppName) =>
        EnqueueAsync(() => RaiseForgotten(store.ForgetFiles(paths, sourceAppName, time.GetUtcNow())));

    public Task ForgetTextAsync(string text, string? sourceAppName) => EnqueueAsync(() => RaiseForgotten(store.ForgetText(text, sourceAppName, time.GetUtcNow())));

    public Task<IReadOnlyList<ForgottenItem>> GetForgottenAsync() => Task.Run(store.GetForgotten);

    /// <summary>The fingerprints of everything forgotten: other apps' lists leave it out, too.</summary>
    public Task<IReadOnlySet<string>> GetForgottenFingerprintsAsync() => Task.Run(store.GetForgottenFingerprints);

    public Task<bool> AllowAgainAsync(long forgottenId) => EnqueueAsync(() =>
    {
        bool removed = store.RemoveForgotten(forgottenId);
        RaiseForgottenChanged();
        return removed;
    });

    public Task<int> AllowAllAgainAsync() => EnqueueAsync(() =>
    {
        int removed = store.ClearForgotten();
        RaiseForgottenChanged();
        return removed;
    });

    public Task<RetentionStats> GetRetentionStatsAsync() => Task.Run(store.GetRetentionStats);

    /// <summary>How many entries these limits would delete.</summary>
    public Task<int> CountBeyondAsync(RetentionPolicy limits) => EnqueueAsync(() => store.Prune(limits, time.GetUtcNow(), onlyCount: true).Removed);

    /// <summary>Applies the limits. Entries grow old by themselves, so this is needed without a new copy, too.</summary>
    public Task<int> PruneAsync() => EnqueueAsync(() =>
    {
        int removed = ApplyLimits();
        if (removed > 0)
        {
            Raise(ClipChangeKind.Reset);
        }

        return removed;
    });

    /// <summary>What the lists of other apps stored here, in parts that can be deleted one by one; empty parts are left out.</summary>
    public Task<IReadOnlyDictionary<StoredSource, IReadOnlyList<StoredCount>>> CountStoredAsync() => Task.Run<IReadOnlyDictionary<StoredSource, IReadOnlyList<StoredCount>>>(() =>
        StoredData.Sources.ToDictionary(source => source, IReadOnlyList<StoredCount> (source) =>
            [.. StoredData.PartsOf(source).Select(part => new StoredCount(part, Count(part))).Where(stored => stored.Count > 0)]));

    public Task DeleteStoredAsync(IReadOnlyList<StoredPart> parts)
    {
        return EnqueueAsync(() =>
        {
            int entries = store.DeleteStored([.. parts.SelectMany(part => part.Selections)], time.GetUtcNow());
            foreach (var part in parts)
            {
                if (part.Agent is { } agent)
                {
                    store.ClearPrompts(agent);
                    RaisePromptsChanged(agent);
                }
                else if (part.StateName is { } list)
                {
                    store.SetStateValue(list, string.Empty);
                }
            }

            AppLog.Info($"Deleted {entries:N0} entries of other apps' lists.");
            Raise(ClipChangeKind.Reset);
        });
    }

    private long Count(StoredPart part) => part switch
    {
        { Agent: { } agent } => store.GetPromptStats(agent).Distinct,
        { StateName: null } => store.CountStored(part.Selections),
        { Kind: StoredPartKind.KeptCommands, StateName: { } name } => CmdHistory.ParseKept(store.GetStateValue(name)).Count,
        { StateName: EverythingTab.HiddenStateName } => EverythingTab.ParseHidden(store.GetStateValue(part.StateName)).Count,
        _ => ShellTab.ParseHidden(store.GetStateValue(part.StateName)).Count,
    };

    private void RaiseDeleted(IReadOnlyList<long> deleted)
    {
        if (deleted.Count == 1)
        {
            Raise(ClipChangeKind.Removed, id: deleted[0]);
        }
        else if (deleted.Count > 1)
        {
            AppLog.Info($"Deleted {deleted.Count:N0} entries at once.");
            Raise(ClipChangeKind.Reset);
        }
    }

    private ForgetResult? RaiseForgotten(ForgetResult? result)
    {
        foreach (long id in result?.RemovedIds ?? [])
        {
            Raise(ClipChangeKind.Removed, id: id);
        }

        RaiseForgottenChanged();
        return result;
    }

    private void RaiseForgottenChanged() => Notify(() => ForgottenChanged?.Invoke(this, EventArgs.Empty));

    private int ApplyLimits()
    {
        var limits = rulesProvider().Retention;
        var pruned = store.Prune(limits, time.GetUtcNow());
        if (pruned.CountedBytes is { } used)
        {
            budgetWarnings ??= new HistoryBudgetWarnings(store.GetStateValue(HistoryBudgetWarnings.StateName));
            string before = budgetWarnings.State;
            var warning = budgetWarnings.Check(used, limits.MaxTotalBytes, pruned.RemovedForSize > 0);
            if (budgetWarnings.State != before)
            {
                store.SetStateValue(HistoryBudgetWarnings.StateName, budgetWarnings.State);
            }

            if (warning is not null)
            {
                Notify(() => BudgetWarning?.Invoke(this, warning));
            }
        }

        return pruned.Removed;
    }

    private static bool IsCleared(ClipEntry entry, bool includePinned) => includePinned || (!entry.IsPinned && entry.GroupIds.Count == 0);

    /// <param name="ids">Null for all.</param>
    private IReadOnlyList<ClipEntry> ScreenshotsOf(IReadOnlyList<long>? ids) => ScreenshotsIn(() => store.GetEntriesWithFile(ids));

    private IReadOnlyList<ClipEntry> ScreenshotsIn(Func<IReadOnlyList<ClipEntry>> withFile) => FileRecycler is null ? [] :
        [.. withFile().Where(entry => entry is { Kind: ClipKind.Image, Origin: ClipOrigin.WindowsScreenshot or ClipOrigin.ShareX })];

    /// <summary>The files that no other entry stands for, and that nobody changed since they were saved.</summary>
    private List<string> Recyclable(IEnumerable<ClipEntry> deleted, IReadOnlySet<string> needed) =>
    [
        .. deleted.Select(entry => entry.File!).DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase)
            .Where(file => !needed.Contains(file.Path) && FileRecycler?.Stamp(file.Path) is { } now
                && file.SizeBytes == now.Length && file.ModifiedUtc?.ToUnixTimeMilliseconds() == now.Modified.ToUnixTimeMilliseconds())
            .Select(file => file.Path),
    ];

    private Task RecycleAsync(IReadOnlyList<ClipEntry> deleted) => deleted.Count == 0 || FileRecycler is not { } recycler ? Task.CompletedTask : Task.Run(async () =>
    {
        try
        {
            var files = Recyclable(deleted, store.GetFilePaths());
            int failed = files.Count == 0 ? 0 : (await recycler.RecycleAsync(files).ConfigureAwait(false)).Failed;
            if (failed > 0)
            {
                Notify(() => RecyclingFailed?.Invoke(this, failed));
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Moving screenshot files to the Recycle Bin failed.", ex);
            Notify(() => RecyclingFailed?.Invoke(this, deleted.Count));
        }
    });
}
