using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Services;

public sealed partial class ClipHistoryService
{
    /// <summary>Reads the text in an entry's picture with what Windows offers for it.</summary>
    public Func<long, CancellationToken, Task<string>>? PictureReader { get; set; }

    /// <summary>The text in a picture: read once, then stored.</summary>
    public async Task<PictureTextResult> GetPictureTextAsync(long id, CancellationToken cancellationToken = default)
    {
        try
        {
            var entry = await GetEntryAsync(id).ConfigureAwait(false);
            if (entry is not { Kind: ClipKind.Image } || PictureReader is not { } read)
            {
                return PictureTextResult.Failed;
            }

            if (entry.PictureText is { } stored)
            {
                return PictureTextResult.FromText(stored);
            }

            string text = (await read(id, cancellationToken).ConfigureAwait(false)).Trim();
            bool kept = await EnqueueAsync(() =>
            {
                var updated = store.SetPictureText(id, text);
                if (updated is not null && text.Length > 0)
                {
                    Raise(ClipChangeKind.Updated, updated);
                }

                return updated is not null;
            }).ConfigureAwait(false);
            return kept ? PictureTextResult.FromText(text) : PictureTextResult.Failed;
        }
        catch (NotSupportedException)
        {
            return PictureTextResult.NoLanguage;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn($"Reading the text of the picture of entry {id} failed: {ex.Message}");
            return PictureTextResult.Failed;
        }
    }

    /// <summary>Whether searches look in the text of pictures.</summary>
    public Task SetPictureTextSearchableAsync(bool searchable) => EnqueueAsync(() =>
    {
        if (store.SetPictureTextSearchable(searchable) > 0)
        {
            Raise(ClipChangeKind.Reset);
        }
    });
}
