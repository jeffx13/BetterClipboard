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
using BetterClipboard.Windows.Imaging;
using BetterClipboard.Windows.Input;
using BetterClipboard.Windows.Shell;
using Microsoft.UI;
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
    private const double PeekWidth = 640;
    private const double PeekHeight = 480;

    private bool pasting;
    private long? reading;

    internal static bool CanView(PanelItem item) => item.Kind != ClipKind.Color && item.Outside is not OpenedFile;

    /// <summary>What deleting means for these items: those another program lists are only hidden here.</summary>
    internal static string DeleteName(params ReadOnlySpan<PanelItem> items) =>
        items is [var one] ? one.Outside switch
        {
            OpenedFile => UiText.Translate("Hide until opened again"),
            TypedCommand => UiText.Translate("Hide until typed again"),
            SentPrompt => UiText.Translate("Delete until sent again"),
            _ => UiText.Translate("Delete"),
        }
        : AreOnlyHidden(items) ? UiText.Translate("Hide")
        : UiText.Translate("Delete");

    internal static string DeleteGlyph(params ReadOnlySpan<PanelItem> items) => AreOnlyHidden(items) ? "\uED1A" : "\uE74D";

    private static bool AreOnlyHidden(ReadOnlySpan<PanelItem> items)
    {
        foreach (var item in items)
        {
            if (item.Outside is not (OpenedFile or TypedCommand))
            {
                return false;
            }
        }

        return true;
    }

    internal void DeleteChosen() => _ = DeleteAsync(List.Chosen);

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
        var ground = new Border { Child = picture };
        var tip = new ToolTip { Content = ground, Padding = new Thickness(4), MaxWidth = PeekWidth + 10 };
        tip.Opened += (_, _) => _ = ShowAsync();
        return tip;

        async Task ShowAsync()
        {
            var size = FitPicture(entry, PeekWidth, PeekHeight);
            (picture.Width, picture.Height) = (size.Width, size.Height);
            ground.Background ??= await ReadGroundAsync(await GetThumbnailAsync(entry.Id));
            picture.Source ??= await ReadBitmapAsync(await app.GetPictureAsync(entry.Id));
        }
    }

    /// <summary>What a see-through picture needs behind it to be readable in both themes: light behind dark writing, dark behind light.</summary>
    /// <param name="encoded">The picture, or a small copy of it, which is faster.</param>
    internal static async Task<Brush?> ReadGroundAsync(byte[]? encoded)
    {
        try
        {
            return encoded is { Length: > 0 } && await Task.Run(() => ImageCodec.IsDarkOnNothingAsync(encoded, CancellationToken.None)) is { } dark
                ? new SolidColorBrush(dark ? ColorHelper.FromArgb(255, 0xF3, 0xF3, 0xF3) : ColorHelper.FromArgb(255, 0x20, 0x20, 0x20))
                : null;
        }
        catch (Exception ex)
        {
            AppLog.Warn($"A picture cannot be read for its ground: {ex.Message}");
            return null;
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

    /// <param name="copied">It went to the clipboard only: a panel that stays says so, as nothing else shows it.</param>
    private void Report(string? problem, bool copied = false)
    {
        if (problem is not null)
        {
            Notify(problem);
        }
        else if (copied && window.IsOpen)
        {
            Notify(UiText.Translate("Copied"));
        }
    }

    // Pasting and copying

    /// <param name="index">The item's place, counted from the newest one; null for what is selected.</param>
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
            if (!window.IsOpen || (index is { } place ? List.Items.ElementAtOrDefault(List.FirstIndex + place) : List.Selected) is not { } item)
            {
                return;
            }

            if (index is null && List.HasSeveralSelected)
            {
                await PasteTogetherAsync(List.Chosen, tidy: false, paste: true);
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

    private async Task PasteAsync(PanelItem item, bool plainText, bool paste = true, PasteTimeline? timeline = null)
    {
        var asked = Place;
        var put = item.Outside is { } outside
            ? await app.ReadForPasteAsync(outside, plainText, timeline)
            : await app.ReadForPasteAsync(item.Entry, plainText, timeline);
        await PasteLateAsync(asked, paste, put);
    }

    private Task CopyChosenAsync() => List.HasSeveralSelected
        ? PasteTogetherAsync(List.Chosen, tidy: false, paste: false)
        : PasteAsync(List.Selected!, plainText: false, paste: false);

    /// <summary>This opening of the panel, and the window its pastes go to.</summary>
    private (int Opening, nint Window) Place => (window.TimesOpened, app.PasteTarget?.TargetWindow ?? 0);

    /// <summary>For what can take seconds to get ready. The user may be in another app by then, where nothing may be typed.</summary>
    /// <param name="asked">Where the user was when they asked for it.</param>
    /// <returns>Whether it is on the clipboard now.</returns>
    private async Task<bool> PasteLateAsync((int Opening, nint Window) asked, bool paste, Func<bool, Task<string?>> put)
    {
        if (!window.IsOpen || Place.Opening != asked.Opening)
        {
            return false;
        }

        bool left = paste && Place.Window != asked.Window;
        var problem = await put(paste && !left);
        Report(problem, copied: !paste);
        if (problem is null && left)
        {
            Notify(UiText.Translate("On the clipboard now, not pasted: you were in another window by then."));
        }

        return problem is null;
    }

    /// <summary>In the order they were copied in. Pictures and files go in as files; among texts, only the texts do.</summary>
    private async Task PasteTogetherAsync(IReadOnlyList<PanelItem> chosen, bool tidy, bool paste)
    {
        var asked = Place;
        var items = chosen.Reverse().OrderBy(item => item.Entry.LastUsedUtc).ToList();
        if (!tidy && items.All(item => item.Kind is ClipKind.Image or ClipKind.Files))
        {
            var files = new List<string>();
            foreach (var item in items)
            {
                if (item.Kind == ClipKind.Files)
                {
                    files.AddRange(await PathsOfAsync(item));
                }
                else if (await app.SavePictureAsync(item.Entry) is { Path: { } saved })
                {
                    files.Add(saved);
                }
            }

            await PasteLateAsync(asked, paste, now => files.Count > 0
                ? app.PasteFilesAsync(files, now)
                : Task.FromResult<string?>(UiText.Translate("There is nothing to paste in this item.")));
            return;
        }

        var texts = new List<string?>(items.Count);
        foreach (var item in items)
        {
            texts.Add(item.Kind == ClipKind.Image ? null : await TextOfAsync(item));
        }

        string joined = CardSelection.JoinTexts(texts);
        if (joined.Length == 0)
        {
            Notify(UiText.Translate("This item has no text to paste."));
            return;
        }

        var only = texts.Where(text => !string.IsNullOrEmpty(text)).ToList() is [var one] ? one : null;
        bool done = await PasteLateAsync(asked, paste, now => app.PasteTextAsync(tidy ? TextTransforms.Tidy(joined) : joined, tidy ? joined : only, now));
        int pictures = items.Count(item => item.Kind == ClipKind.Image);
        if (done && pictures > 0)
        {
            app.Tell(UiText.Plural(pictures, $"Texts only: {pictures:N0} picture was left out", $"Texts only: {pictures:N0} pictures were left out"));
        }
    }

    private async Task TidyChosenAsync(bool paste)
    {
        if (List.HasSeveralSelected)
        {
            await PasteTogetherAsync(List.Chosen, tidy: true, paste);
        }
        else if (List.Selected is { Kind: ClipKind.Image } picture)
        {
            await PasteTextOfPictureAsync(picture, tidy: true, paste);
        }
        else if (List.Selected is { IsText: true } item)
        {
            await TransformAsync(item, TextTransform.Tidy, paste);
        }
        else
        {
            Notify(UiText.Translate("There is nothing to tidy in this item."));
        }
    }

    private async Task TransformAsync(PanelItem item, TextTransform transform, bool paste)
    {
        var asked = Place;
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
            await PasteLateAsync(asked, paste, now => app.PasteTextAsync(result, text, now));
        }
    }

    private async Task PasteColorAsync(PanelItem item, string text) =>
        Report(await app.PasteTextAsync(text, item.Entry.Preview, paste: true), copied: false);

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
        var asked = Place;
        var (text, problem) = await app.ReadPictureTextAsync(item.Entry);
        reading = null;
        await PasteLateAsync(asked, paste, now =>
        {
            EndMessage();
            return text is null ? Task.FromResult(problem) : app.PasteTextAsync(tidy ? TextTransforms.Tidy(text) : text, madeFrom: null, now);
        });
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

    private void PinChosen() => TogglePin([.. List.Chosen]);

    internal void TogglePin(params IReadOnlyList<PanelItem> items) => SetPinned(items, items.Any(item => !item.Entry.IsPinned));

    private void SetPinned(IReadOnlyList<PanelItem> items, bool pin)
    {
        foreach (var item in items.Where(item => item.Entry.IsPinned != pin))
        {
            _ = item.Outside is { } outside ? app.KeepAsync(outside, pin: true) : app.History.SetPinnedAsync(item.Id, pin);
        }
    }

    private async Task DeleteAsync(IReadOnlyList<PanelItem> items)
    {
        if (items.Count == 0)
        {
            return;
        }

        var deleting = List.DeleteAsync(items);
        OfferUndo();
        if (!await deleting)
        {
            TellNotDeleted();
        }
    }

    private void UndoDeletes()
    {
        EndUndo();
        List.UndoDeletes();
    }

    private async Task ClearHistoryAsync()
    {
        // What was deleted before goes, or comes back, together with this.
        undoTimer.Stop();
        try
        {
            await List.ClearAsync();
            if (!List.CanUndo)
            {
                Notify(UiText.Translate("Nothing to delete: pinned and grouped items stay."));
                return;
            }

            OfferUndo();
            int files = await app.History.CountScreenshotFilesAsync(includePinned: false);
            if (files > 0 && List.CanUndo)
            {
                filesToRecycle = files;
                OfferUndo();
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("Clearing the history failed.", ex);
            Notify(UiText.Translate("The history could not be cleared. Try again."));
            if (List.CanUndo)
            {
                undoTimer.Start();
            }
        }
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
            await DeleteAsync(items);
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
            TellNotDeleted();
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

    private Task ShowInExplorerAsync(string path) => LaunchAsync(async () => FileOnDisk.Check(path) == FilePresence.Missing
        ? UiText.Translate("The file was moved or deleted.")
        : await AppController.OpenAsync("explorer.exe", $"/select,\"{path}\""));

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
        if (window.StaysOpen)
        {
            window.PutAwayAfterLaunch();
        }
        else
        {
            // Nothing takes the keys from here: they go back to the app.
            window.CloseByUser();
        }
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
            return new FloatPicture((int)decoder.PixelWidth, (int)decoder.PixelHeight, encoded, await ReadGroundAsync(await GetThumbnailAsync(item.Id)));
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
