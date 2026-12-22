using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Windows.Imaging;

namespace BetterClipboard.App;

/// <summary>What is inside an item: its text, its picture, the text in its picture, and edits of it that were not saved.</summary>
public sealed partial class AppController
{
    private const int KeepSavedPicturesDays = 30;

    private readonly ClipboardPictures pictures = new();
    private PictureTextBackfill? pictureText;
    private bool? appliedPictureTextSearch;
    private List<EditDraft> drafts = [];

    /// <summary>An edit was left without saving it, or such an edit is gone.</summary>
    public event EventHandler? DraftsChanged;

    private string SavedPicturesFolder => TempImageFiles.RootIn(Path.GetTempPath(), Paths.InstanceScope);

    /// <summary>The whole text as it was copied; a line per path for files. Null when the item has none.</summary>
    public async Task<string?> GetTextAsync(ClipEntry entry, CancellationToken cancellationToken = default)
    {
        string[] names = entry.Kind == ClipKind.Files
            ? [ClipFormatNames.HDrop]
            : [ClipFormatNames.UnicodeText, ClipFormatNames.Html, ClipFormatNames.Rtf];
        var format = await History.GetFirstFormatAsync(entry.Id, names).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        return format?.Name switch
        {
            null => null,
            ClipFormatNames.HDrop => string.Join("\r\n", DropFilesCodec.Decode(format.Data)),
            ClipFormatNames.UnicodeText => UnicodeTextCodec.Decode(format.Data),
            ClipFormatNames.Html => HtmlClipboardFormat.ExtractFragment(format.Data),
            _ => System.Text.Encoding.Latin1.GetString(format.Data).TrimEnd('\0'),
        };
    }

    public async Task<string?> GetTextAsync(OutsideItem item)
    {
        return item is OpenedFile file
            ? file.Pick.FullPath
            : (await item.FormatsAsync(History, plainText: true)).FirstOrDefault(f => f.Name == ClipFormatNames.UnicodeText) is { } text
                ? UnicodeTextCodec.Decode(text.Data)
                : null;
    }

    /// <summary>The picture as a file that Windows can show: PNG as copied, or a bitmap.</summary>
    public async Task<byte[]?> GetPictureAsync(long id, CancellationToken cancellationToken = default)
    {
        var stored = await History.GetFirstFormatAsync(id, ContentClassifier.PrimaryImageFormats).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            return stored is null || stored.Name is ClipFormatNames.Png or ClipFormatNames.PngMime ? stored?.Data : DibImage.ToBmpFile(stored.Data);
        }
        catch (FormatException ex)
        {
            AppLog.Warn($"The picture of entry {id} cannot be shown: {ex.Message}");
            return null;
        }
    }

    /// <summary>Saves a picture in the temporary folder, for programs that want a file.</summary>
    public async Task<(string? Path, string? Problem)> SavePictureAsync(ClipEntry entry)
    {
        try
        {
            var png = await GetPngAsync(entry.Id, CancellationToken.None);
            if (png is null)
            {
                return (null, UiText.Translate("This picture could not be read."));
            }

            string name = TempImageFiles.FileNameFor(entry.File, entry.CreatedUtc, TimeZoneInfo.Local);
            return (await Task.Run(() => TempImageFiles.Save(SavedPicturesFolder, entry.ContentHash, name, png, DateTimeOffset.UtcNow)), null);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Saving the picture of entry {entry.Id} failed: {ex.Message}");
            return (null, UiText.Format($"Could not save the picture: {ex.Message}"));
        }
    }

    public async Task<(string? Text, string? Problem)> ReadPictureTextAsync(ClipEntry entry)
    {
        try
        {
            var read = await History.GetPictureTextAsync(entry.Id);
            return read.Problem() is { } problem ? (null, problem) : (read.Text, null);
        }
        catch (NotSupportedException)
        {
            return (null, PictureTextResult.NoLanguage.Problem());
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Reading the text in the picture of entry {entry.Id} failed: {ex.Message}");
            return (null, PictureTextResult.Failed.Problem());
        }
    }

    public EditDraft? DraftOf(string key) => drafts.Find(d => d.Key == key);

    public void KeepDraft(EditDraft draft)
    {
        drafts = [draft, .. drafts.Where(d => d.Key != draft.Key)];
        _ = SaveDraftsAsync();
    }

    public void DropDraft(string key)
    {
        if (drafts.RemoveAll(d => d.Key == key) > 0)
        {
            _ = SaveDraftsAsync();
        }
    }

    /// <summary>Text recognition and reading ahead rest while the panel is open, so that it stays quick.</summary>
    internal void NotePanelOpen(bool open) => pictureText?.SetPanelOpen(open);

    private async Task<byte[]?> GetPngAsync(long id, CancellationToken cancellationToken)
    {
        var stored = await History.GetFirstFormatAsync(id, ContentClassifier.PrimaryImageFormats).ConfigureAwait(false);
        return stored is null || stored.Name is ClipFormatNames.Png or ClipFormatNames.PngMime
            ? stored?.Data
            : await pictures.ToPngAsync([stored], cancellationToken).ConfigureAwait(false);
    }

    private void StartPictures()
    {
        pictureText = new PictureTextBackfill(History, TimeSpan.FromSeconds(2));
        History.PictureReader = async (id, cancellationToken) =>
        {
            var png = await GetPngAsync(id, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("The picture could not be read.");
            return await Task.Run(() => PictureText.RecognizeAsync(png, cancellationToken), cancellationToken).ConfigureAwait(false);
        };
        History.Changed += (_, e) =>
        {
            if (e is { Kind: ClipChangeKind.Reset } or { Kind: ClipChangeKind.Added, Entry.Kind: ClipKind.Image })
            {
                pictureText.Wake();
            }
        };
        ApplyPictureTextSearch();
        _ = Task.Run(() =>
        {
            try
            {
                TempImageFiles.Clean(SavedPicturesFolder, DateTimeOffset.UtcNow, KeepSavedPicturesDays);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Cleaning the folder of saved pictures failed: {ex.Message}");
            }
        });
    }

    private void ApplyPictureTextSearch()
    {
        bool search = Settings.Current.SearchPictureText;
        if (appliedPictureTextSearch != search)
        {
            appliedPictureTextSearch = search;
            _ = History.SetPictureTextSearchableAsync(search);
            pictureText?.SetEnabled(search);
        }
    }

    private async Task LoadDraftsAsync()
    {
        try
        {
            var kept = EditDrafts.Parse(await History.GetStateValueAsync(EditDrafts.StateName));
            drafts.AddRange(kept.Where(d => !drafts.Exists(known => known.Key == d.Key)));
            await DropDraftsOfGoneItemsAsync();
            DraftsChanged?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Reading the unsaved edits failed: {ex.Message}");
        }
    }

    private void NoteChangeForDrafts(ClipChangedEventArgs change)
    {
        if (drafts.Count == 0)
        {
            return;
        }

        if (change is { Kind: ClipChangeKind.Removed, EntryId: { } id })
        {
            DropDraft(EditDrafts.EntryKey(id));
        }
        else if (change.Kind == ClipChangeKind.Reset)
        {
            _ = DropDraftsOfGoneItemsAsync();
        }
    }

    private async Task DropDraftsOfGoneItemsAsync()
    {
        foreach (var draft in drafts.ToList())
        {
            if (EditDrafts.TryGetEntryId(draft.Key, out long id) && await History.GetEntryAsync(id) is null)
            {
                DropDraft(draft.Key);
            }
        }
    }

    private async Task SaveDraftsAsync()
    {
        DraftsChanged?.Invoke(this, EventArgs.Empty);
        try
        {
            await History.SetStateValueAsync(EditDrafts.StateName, EditDrafts.Format(drafts));
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Keeping the unsaved edits failed: {ex.Message}");
        }
    }
}
