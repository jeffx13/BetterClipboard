using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Services;

public sealed partial class ClipHistoryService
{
    public Task<int> ExportPinnedAsync(string path, string password) => Task.Run(() =>
    {
        int count = PinnedTransfer.Export(store, path, password);
        AppLog.Info($"Exported {count:N0} pinned items.");
        return count;
    });

    public async Task<PinnedImportResult> ImportPinnedAsync(string path, string password)
    {
        var export = await Task.Run(() => PinnedTransfer.Read(path, password)).ConfigureAwait(false);
        PinnedTransferException? failure = null;
        var result = await EnqueueAsync(() =>
        {
            try
            {
                var applied = PinnedTransfer.Apply(store, export, time.GetUtcNow());
                if (applied.Added > 0 || applied.Updated > 0)
                {
                    AppLog.Info($"Imported {applied.Added:N0} pinned items ({applied.Updated:N0} already there and updated, {applied.Skipped:N0} already there, {applied.GroupsCreated:N0} groups made).");
                    Raise(new ClipChangedEventArgs(ClipChangeKind.Reset));
                    if (applied.GroupsCreated > 0)
                    {
                        RaiseGroupsChanged();
                    }
                }

                return Task.FromResult<PinnedImportResult?>(applied);
            }
            catch (PinnedTransferException ex)
            {
                failure = ex;
                return Task.FromResult<PinnedImportResult?>(null);
            }
        }).ConfigureAwait(false);
        return result ?? throw failure!;
    }
}
