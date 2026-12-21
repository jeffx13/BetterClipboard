using BetterClipboard.App.ViewModels;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Windows.Input;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace BetterClipboard.App.Views;

public sealed partial class ClipboardFlyout
{
    private void FloatCard(ClipItemViewModel card)
    {
        HidePeek();
        _ = FloatCardAsync(card);
    }

    private async Task FloatCardAsync(ClipItemViewModel card)
    {
        try
        {
            FloatPicture? picture = null;
            string? text = null;
            if (card.Kind == ClipKind.Image)
            {
                picture = await LoadFloatPictureAsync(card).ConfigureAwait(true);
            }
            else
            {
                text = card.Pick is { } pick ? pick.FullPath : await LoadCardTextAsync(card, CancellationToken.None).ConfigureAwait(true) ?? card.Preview;
            }

            if (picture is null && string.IsNullOrEmpty(text))
            {
                ShowFileProblem(UiText.Translate("This card has no text or picture to float."));
                return;
            }

            var (workArea, scale) = MonitorLookup.FromWindow(hwnd);
            var position = AppWindow.Position;
            var size = AppWindow.Size;
            var work = new FloatRect(workArea.Left, workArea.Top, workArea.Width, workArea.Height);
            var anchor = new FloatRect(position.X, position.Y, size.Width, size.Height);
            Func<Task> copy = card.Pick is null && card.Command is null && card.Prompt is null && card.Id > 0
                ? () => controller.CopyForFloatAsync(card.Entry)
                : () => controller.CopyTextAsync(text ?? string.Empty);
            controller.OpenFloat(text, picture, copy, work, scale, anchor);
            Dismiss(restoreFocus: true);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Floating card {card.Id} failed.", ex);
        }
    }

    private async Task<FloatPicture?> LoadFloatPictureAsync(ClipItemViewModel card)
    {
        try
        {
            var encoded = await controller.GetImageForDisplayAsync(card.Id, CancellationToken.None).ConfigureAwait(true);
            if (encoded is { Length: > 0 })
            {
                using var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(encoded.AsBuffer());
                stream.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(stream);
                return new FloatPicture((int)decoder.PixelWidth, (int)decoder.PixelHeight, encoded, null);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Reading the picture of card {card.Id} for a float failed: {ex.Message}");
        }

        return card.Thumbnail as BitmapImage is { } thumbnail ? new FloatPicture(thumbnail.PixelWidth, thumbnail.PixelHeight, null, thumbnail) : null;
    }

    private void AddFloatItem(MenuFlyout menu, ClipItemViewModel item) =>
        menu.Items.Add(MenuItem(UiText.Translate("Float on screen"), "\uE718", "F4", () => DispatcherQueue.TryEnqueueGuarded(() => FloatCard(item))));
}
