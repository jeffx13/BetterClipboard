using System.Runtime.InteropServices.WindowsRuntime;
using BetterClipboard.App.Viewer;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Editing;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Settings;
using BetterClipboard.Windows.Input;
using BetterClipboard.Windows.Shell;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace BetterClipboard.App.Panel;

/// <summary>What the panel does with the items the user chose.</summary>
public sealed partial class PanelView
{
    private const double PeekSize = 480;

    private bool pasting;
    private long? reading;

    internal static bool CanView(PanelItem item) => item.Kind != ClipKind.Color && item.Outside is not OpenedFile;

    internal static string DeleteName(PanelItem item) => item.Outside switch
    {
        OpenedFile => UiText.Translate("Hide until opened again"),
        TypedCommand => UiText.Translate("Hide until typed again"),
        SentPrompt => UiText.Translate("Delete until sent again"),
        _ => UiText.Translate("Delete"),
    };

    internal void DeleteChosen() => Delete(List.Chosen);

    internal void ViewSelected()
    {
        if (List.Selected is { } item && CanView(item))
        {
            window.OpenViewer(item, edit: false);
        }
    }

    internal void TidyChosen(bool paste) => _ = TidyChosenAsync(paste);

    /// <summary>The larger picture shown while the pointer rests on a small one.</summary>
    internal ToolTip CreatePicturePeek(ClipEntry entry)
    {
        var picture = new Image { Stretch = Stretch.Uniform };
        var tip = new ToolTip { Content = picture, Padding = new Thickness(4), MaxWidth = PeekSize + 10 };
        tip.Opened += (_, _) => _ = ShowAsync();
        return tip;

        async Task ShowAsync()
        {
            var size = FitPicture(entry, PeekSize, double.NegativeInfinity);
            (picture.Width, picture.Height) = (size.Width, size.Height);
            picture.Source ??= await ReadBitmapAsync(await app.GetPictureAsync(entry.Id));
        }
    }

    internal static async Task<BitmapImage?> ReadBitmapAsync(byte[]? encoded)
    {
        if (encoded is not { Length: > 0 })
        {
            return null;
        }

        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(encoded.AsBuffer());
            stream.Seek(0);
            var bitmap = new BitmapImage();
            await bitmap.SetSourceAsync(stream);
            return bitmap;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"A picture cannot be shown: {ex.Message}");
            return null;
        }
    }

    private void Report(string? problem)
    {
        if (problem is not null)
        {
            Notify(problem);
        }
    }

    // Pasting and copying

    /// <param name="index">The item's place in the list; null for what is selected.</param>
    /// <param name="onTop">Held on top of the keys themselves: Shift pastes plain text, Ctrl runs a command.</param>
    private async Task PasteOnceAsync(int? index, HotkeyModifiers onTop)
    {
        if (pasting)
        {
            return;
        }

        pasting = true;
        try
        {
            var timeline = new PasteTimeline();
            await SettleAsync();
            timeline.Mark("search");
            bool shift = (onTop & HotkeyModifiers.Shift) != 0;
            if (!window.IsOpen || (index is { } place ? List.Items.ElementAtOrDefault(place) : List.Selected) is not { } item)
            {
                return;
            }

            if (index is null && List.HasSeveralSelected)
            {
                await PasteTogetherAsync(tidy: false, paste: true);
            }
            else if ((onTop & HotkeyModifiers.Control) != 0 && item.Outside is null && item.Entry.HasRunHistory)
            {
                await RunCommandAsync(item, asAdministrator: shift);
            }
            else
            {
                await PasteAsync(item, plainText: shift, timeline: timeline);
            }
        }
        finally
        {
            pasting = false;
        }
    }

    private async Task PasteAsync(PanelItem item, bool plainText, bool paste = true, PasteTimeline? timeline = null) =>
        Report(item.Outside is { } outside
            ? await app.PasteAsync(outside, plainText, paste, timeline)
            : await app.PasteAsync(item.Entry, plainText, paste, timeline));

    private Task CopyChosenAsync() => List.HasSeveralSelected
        ? PasteTogetherAsync(tidy: false, paste: false)
        : PasteAsync(List.Selected!, plainText: false, paste: false);

    private async Task PasteTogetherAsync(bool tidy, bool paste)
    {
        var items = List.Chosen;
        var texts = new List<string?>(items.Count);
        foreach (var item in items)
        {
            texts.Add(item.Kind == ClipKind.Image ? null : await TextOfAsync(item));
        }

        string joined = CardSelection.JoinTexts(texts);
        if (joined.Length == 0 && !tidy)
        {
            await PasteAsync(items[0], plainText: false, paste);
        }
        else if (joined.Length == 0)
        {
            Notify(UiText.Translate("This item has no text to paste."));
        }
        else
        {
            var only = texts.Where(text => !string.IsNullOrEmpty(text)).ToList() is [var one] ? one : null;
            Report(await app.PasteTextAsync(tidy ? TextTransforms.Tidy(joined) : joined, tidy ? joined : only, paste));
        }
    }

    private async Task TidyChosenAsync(bool paste)
    {
        if (List.HasSeveralSelected)
        {
            await PasteTogetherAsync(tidy: true, paste);
        }
        else if (List.Selected is { Kind: ClipKind.Image } picture)
        {
            await PasteTextOfPictureAsync(picture, tidy: true, paste);
        }
        else if (List.Selected is { IsText: true } item)
        {
            await TransformAsync(item, TextTransform.Tidy, paste);
        }
    }

    private async Task TransformAsync(PanelItem item, TextTransform transform, bool paste)
    {
        if (await TextOfAsync(item) is not { Length: > 0 } text)
        {
            Notify(UiText.Translate("This item has no text to paste."));
        }
        else if (!TextTransforms.TryApply(transform, text, out var result))
        {
            Notify(UiText.Translate("That text is not valid JSON, so nothing was pasted."));
        }
        else
        {
            Report(await app.PasteTextAsync(result, text, paste));
        }
    }

    private async Task PasteTextOfPictureAsync(PanelItem item, bool tidy, bool paste)
    {
        if (reading == item.Id)
        {
            return;
        }

        if (item.Entry.PictureText is null)
        {
            Notify(PictureTextResult.ReadingMessage());
        }

        reading = item.Id;
        int opening = window.TimesOpened;
        var (text, problem) = await app.ReadPictureTextAsync(item.Entry);
        reading = null;

        // Reading can take seconds. The user may be in another app by then, where nothing may be typed.
        if (window.IsOpen && window.TimesOpened == opening)
        {
            Report(text is null ? problem : await app.PasteTextAsync(tidy ? TextTransforms.Tidy(text) : text, madeFrom: null, paste));
        }
    }

    private async Task<string?> TextOfAsync(PanelItem item)
    {
        try
        {
            return item.Outside is { } outside ? await app.GetTextAsync(outside) : await app.GetTextAsync(item.Entry);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Reading the text of entry {item.Id} failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Starts something outside the panel, which goes once that worked and otherwise says what went wrong.</summary>
    private async Task LaunchAsync(Func<Task<string?>> launch)
    {
        // Windows lets a program come to the front only if the one that starts it has the keyboard.
        window.TakeKeyboard();
        if (await launch() is { } problem)
        {
            Notify(problem);
        }
        else
        {
            window.PutAwayAfterLaunch();
        }
    }

    private Task RunCommandAsync(PanelItem item, bool asAdministrator) => LaunchAsync(async () =>
        await TextOfAsync(item) is not { Length: > 0 } command ? UiText.Translate("This text could not be loaded.")
        : await app.RunAsync(command, asAdministrator, window.Handle) is { } problem ? UiText.Format($"Not run: {problem}")
        : null);

    // Keeping, deleting and forgetting

    private void PinChosen()
    {
        var items = List.Chosen;
        bool pin = items.Any(item => !item.Entry.IsPinned);
        foreach (var item in items.Where(item => item.Entry.IsPinned != pin))
        {
            _ = item.Outside is { } outside ? app.KeepAsync(outside, pin: true) : app.History.SetPinnedAsync(item.Id, pin);
        }
    }

    private void Delete(IReadOnlyList<PanelItem> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        List.Delete(items);
        int count = List.Deleting.Count;
        bool deleted = List.Deleting.All(item => item.Outside is null or SentPrompt);
        Notify(
            deleted ? UiText.Plural(count, $"Deleted {count:N0} item", $"Deleted {count:N0} items") : UiText.Plural(count, $"Hid {count:N0} item", $"Hid {count:N0} items"),
            UiText.Translate("Undo"),
            UndoDeletes);
    }

    private void UndoDeletes()
    {
        noteTimer.Stop();
        noteIsPassing = false;
        List.UndoDeletes();
        UpdateNote();
    }

    private async Task DeleteListedAsync()
    {
        await SettleAsync();
        if (List.Items.Count == 0 || await List.AllDeletableAsync() is not { } items)
        {
            return;
        }

        if (items.Count > 0)
        {
            Delete(items);
        }
        else
        {
            Notify(UiText.Translate("Nothing to delete: pinned and grouped items stay."));
        }
    }

    private async Task ForgetAsync(PanelItem item)
    {
        List.Drop(item);
        try
        {
            await (item.Outside is { } outside ? outside.ForgetAsync(app.History) : app.History.ForgetAsync(item.Id));
        }
        catch (Exception ex)
        {
            AppLog.Error($"Forgetting entry {item.Id} failed.", ex);
            Notify(UiText.Translate("The item could not be deleted. Try again."));
            _ = List.RefreshAsync();
        }
    }

    private async Task SetTitleAsync(PanelItem item, string title)
    {
        try
        {
            if ((item.Outside is { } outside ? await app.KeepAsync(outside, pin: false) : item.Entry) is { } entry)
            {
                await app.History.SetTitleAsync(entry.Id, title);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Setting the title of entry {item.Id} failed: {ex.Message}");
        }
    }

    private async Task SetInGroupAsync(IReadOnlyList<PanelItem> items, ClipGroup target, bool member)
    {
        try
        {
            foreach (var item in items)
            {
                if (!member)
                {
                    await app.History.RemoveFromGroupAsync(item.Id, target.Id);
                }
                else if ((item.Outside is { } outside ? await app.KeepAsync(outside, pin: false) : item.Entry) is { } entry)
                {
                    await app.History.AddToGroupAsync([entry.Id], target.Id);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Changing the items of group {target.Id} failed: {ex.Message}");
        }
    }

    // Files, folders and floating items

    private async Task<IReadOnlyList<string>> PathsOfAsync(PanelItem item) =>
        item.Outside is OpenedFile file ? [file.Pick.FullPath]
        : ClipEdits.ParsePaths(await TextOfAsync(item) ?? string.Empty).Paths;

    private Task OpenAsync(string target) => LaunchAsync(() => AppController.OpenAsync(target));

    private Task ShowInExplorerAsync(string path) => LaunchAsync(() => AppController.OpenAsync("explorer.exe", $"/select,\"{path}\""));

    private Task ShowInEverythingAsync(string path) =>
        LaunchAsync(async () => await app.ShowInEverythingAsync(path) ? null : UiText.Translate("Everything is not running."));

    private async Task WithPathAsync(PanelItem item, Func<string, Task> act)
    {
        if (await PathsOfAsync(item) is [var path, ..])
        {
            await act(path);
        }
    }

    private async Task WithPictureFileAsync(PanelItem item, bool original, Func<string, Task> act)
    {
        var (path, problem) = original ? (item.Entry.File?.Path, null) : await app.SavePictureAsync(item.Entry);
        if (original && FileOnDisk.Check(path) == FilePresence.Missing)
        {
            problem = UiText.Translate("The file was moved or deleted.");
        }

        if (problem is null && path is not null)
        {
            await act(path);
        }

        Report(problem);
    }

    private async Task FloatAsync(PanelItem item)
    {
        FloatPicture? picture = item.Kind == ClipKind.Image ? await FloatPictureOfAsync(item) : null;
        string? text = item.Kind == ClipKind.Image ? null : await TextOfAsync(item);
        if (picture is null && string.IsNullOrEmpty(text))
        {
            Notify(UiText.Translate("This item has no text or picture to float."));
            return;
        }

        var (workArea, scale) = MonitorLookup.FromWindow(window.Handle);
        var (position, size) = (window.AppWindow.Position, window.AppWindow.Size);

        // Read now, so that Copy gives what the window shows even after the item was edited or deleted.
        var formats = item.Outside is { } outside
            ? await outside.FormatsAsync(app.History, plainText: false)
            : ReplayFormats.Prepare(await app.History.GetFormatsAsync(item.Id), plainTextOnly: false);
        app.OpenFloat(
            text,
            item.IsCode,
            picture,
            () => app.CopyAsync(formats),
            new FloatRect(workArea.Left, workArea.Top, workArea.Width, workArea.Height),
            scale,
            new FloatRect(position.X, position.Y, size.Width, size.Height));
        window.CloseByUser();
    }

    private async Task<FloatPicture?> FloatPictureOfAsync(PanelItem item)
    {
        try
        {
            if (await app.GetPictureAsync(item.Id) is not { Length: > 0 } encoded)
            {
                return null;
            }

            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(encoded.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            return new FloatPicture((int)decoder.PixelWidth, (int)decoder.PixelHeight, encoded);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"The picture of entry {item.Id} cannot float: {ex.Message}");
            return null;
        }
    }

    private void ToggleKeepOpen() => app.Settings.Update(s => s with { KeepPanelOpen = !s.KeepPanelOpen });

    private void KeepOpenButton_Click(object sender, RoutedEventArgs e) => ToggleKeepOpen();

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => OpenSettings();

    private void OpenSettings()
    {
        window.PutAwayAfterLaunch();
        app.ShowSettings();
    }
}
