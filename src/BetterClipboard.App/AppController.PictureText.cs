using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Windows.Imaging;
using BetterClipboard.App.ViewModels;

namespace BetterClipboard.App;

public sealed partial class AppController
{
    private PictureTextBackfill? pictureText;

    private bool? appliedPictureTextSearch;

    private void StartPictureText()
    {
        var backfill = new PictureTextBackfill(History, TimeSpan.FromSeconds(2));
        pictureText = backfill;
        History.PictureReader = ReadPictureTextAsync;
        History.Changed += (_, e) =>
        {
            if (e is { Kind: ClipChangeKind.Added, Entry: { Kind: ClipKind.Image, PictureText: null } picture })
            {
                backfill.Add(picture.Id);
            }
        };
        ApplyPictureTextSettings(Settings.Current);
    }

    private void ApplyPictureTextSettings(AppSettings current)
    {
        ClipItemViewModel.SearchesPictureText = current.SearchPictureText;
        if (appliedPictureTextSearch == current.SearchPictureText || pictureText is null)
        {
            return;
        }

        appliedPictureTextSearch = current.SearchPictureText;
        _ = History.SetPictureTextSearchableAsync(current.SearchPictureText);
        pictureText.SetEnabled(current.SearchPictureText);
    }

    private void NotePictureTextPanel(bool onScreen) => pictureText?.SetPanelOpen(onScreen);

    private async Task<string> ReadPictureTextAsync(long id, CancellationToken cancellationToken)
    {
        var png = await GetImagePngAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException("The picture could not be loaded.");
        return await Task.Run(() => PictureText.RecognizeAsync(png, cancellationToken), cancellationToken).ConfigureAwait(false);
    }
}
