using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Services;

public sealed partial class ClipHistoryService
{
    public Func<long, CancellationToken, Task<string>>? PictureReader { get; set; }

    public async Task<PictureTextResult> GetPictureTextAsync(long id, CancellationToken cancellationToken = default)
    {
        try
        {
            var entry = await Task.Run(() => store.GetEntry(id), cancellationToken).ConfigureAwait(false);
            if (entry is not { Kind: ClipKind.Image })
            {
                return PictureTextResult.Failed;
            }

            if (entry.PictureText is { } stored)
            {
                return PictureTextResult.FromText(stored);
            }

            var reader = PictureReader;
            if (reader is null)
            {
                return PictureTextResult.Failed;
            }

            var result = PictureTextResult.FromText((await reader(id, cancellationToken).ConfigureAwait(false)).Trim());
            var kept = await EnqueueAsync(() =>
            {
                var updated = store.SetPictureText(id, result.Text);
                if (updated is not null && result.HasText)
                {
                    Raise(new ClipChangedEventArgs(ClipChangeKind.Updated, updated));
                }

                return Task.FromResult(updated is not null);
            }).ConfigureAwait(false);
            return kept ? result : PictureTextResult.Failed;
        }
        catch (NotSupportedException)
        {
            return PictureTextResult.NoLanguage;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn($"Reading the text of the picture of entry {id} failed ({ex.GetType().Name}: {ex.Message}).");
            return PictureTextResult.Failed;
        }
    }

    public Task SetPictureTextSearchableAsync(bool searchable) => EnqueueAsync(() =>
    {
        if (store.SetPictureTextSearchable(searchable) > 0)
        {
            Raise(new ClipChangedEventArgs(ClipChangeKind.Reset));
        }

        return Task.FromResult(true);
    });
}
