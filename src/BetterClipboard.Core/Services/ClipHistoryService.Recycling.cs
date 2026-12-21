using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Services;

public readonly record struct ListedDeletion(int Deleted, int Recycled, int RecycleFailed);

public sealed partial class ClipHistoryService
{
    private volatile IFileRecycler? fileRecycler;

    public IFileRecycler? FileRecycler
    {
        get => fileRecycler;
        set => fileRecycler = value;
    }

    public event EventHandler<RecycleResult>? ScreenshotsRecycled;

    public Task<int> CountScreenshotFilesAsync(bool includePinned)
    {
        if (fileRecycler is not { } recycler)
        {
            return Task.FromResult(0);
        }

        return Task.Run(() =>
        {
            var all = store.GetEntriesWithFile(null);
            var staying = all.Where(entry => !IsClearedBy(entry, includePinned)).Select(entry => entry.File!.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return Unchanged(Candidates(all.Where(entry => IsClearedBy(entry, includePinned)), staying), recycler).Count;
        });
    }

    public async Task<ListedDeletion> DeleteListedAsync(IReadOnlyList<long> ids)
    {
        var (count, deleted) = await EnqueueAsync(() =>
        {
            var files = EntriesWithFiles(ids);
            var removed = store.DeleteMany(ids, time.GetUtcNow());
            if (removed.Count > 0)
            {
                Raise(new ClipChangedEventArgs(ClipChangeKind.Reset));

                AppLog.Info($"Deleted {removed.Count:N0} listed history entr{(removed.Count == 1 ? "y" : "ies")} at once.");
            }

            return Task.FromResult((removed.Count, files));
        }).ConfigureAwait(false);
        var result = await RecycleScreenshotsAsync(deleted, raise: false).ConfigureAwait(false);
        return new ListedDeletion(count, result.Moved, result.Failed);
    }

    private IReadOnlyList<ClipEntry> EntriesWithFiles(IReadOnlyList<long> ids) =>
        fileRecycler is null ? [] : store.GetEntriesWithFile(ids);

    private IReadOnlyList<ClipEntry> EntriesWithFilesToClear(bool includePinned) =>
        fileRecycler is null ? [] : store.GetEntriesWithFile(null).Where(entry => IsClearedBy(entry, includePinned)).ToList();

    private static bool IsClearedBy(ClipEntry entry, bool includePinned) => includePinned || (!entry.IsPinned && entry.GroupIds.Count == 0);

    private static List<SourceFile> Candidates(IEnumerable<ClipEntry> deleted, IReadOnlySet<string> staying) =>
        [.. deleted
            .Where(entry => entry is { Kind: ClipKind.Image, File: not null, Origin: ClipOrigin.WindowsScreenshot or ClipOrigin.ShareX }
                && !staying.Contains(entry.File.Path))
            .Select(entry => entry.File!)
            .DistinctBy(file => file.Path, StringComparer.OrdinalIgnoreCase)];

    private static List<string> Unchanged(IEnumerable<SourceFile> files, IFileRecycler recycler) =>
        [.. files
            .Where(file => recycler.Stamp(file.Path) is { } now
                && file.SizeBytes == now.Length
                && file.ModifiedUtc?.ToUnixTimeMilliseconds() == now.Modified.ToUnixTimeMilliseconds())
            .Select(file => file.Path)];

    private async Task<RecycleResult> RecycleScreenshotsAsync(IReadOnlyList<ClipEntry> deleted, bool raise = true)
    {
        if (fileRecycler is not { } recycler || deleted.Count == 0)
        {
            return default;
        }

        return await Task.Run(async () =>
        {
            List<SourceFile> candidates;
            try
            {
                candidates = Candidates(deleted, store.GetFilePaths());
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Choosing the screenshot files to move to the Recycle Bin failed ({ex.GetType().Name}: {ex.Message}).");
                return default;
            }

            RecycleResult result;
            try
            {
                var paths = Unchanged(candidates, recycler);
                if (paths.Count == 0)
                {
                    return default;
                }

                result = await recycler.RecycleAsync(paths).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Moving screenshot files to the Recycle Bin failed ({ex.GetType().Name}: {ex.Message}).");
                return new RecycleResult(0, candidates.Count);
            }

            AppLog.Info($"Moved {result.Moved:N0} screenshot file(s) to the Recycle Bin{(result.Failed > 0 ? $"; {result.Failed:N0} could not be moved" : string.Empty)}.");
            if (raise)
            {
                try
                {
                    ScreenshotsRecycled?.Invoke(this, result);
                }
                catch (Exception ex)
                {
                    AppLog.Error("A recycling subscriber threw.", ex);
                }
            }

            return result;
        }).ConfigureAwait(false);
    }
}
