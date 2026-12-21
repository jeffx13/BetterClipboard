using BetterClipboard.App.ViewModels;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Input;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Model;
using Microsoft.UI.Xaml.Controls;

namespace BetterClipboard.App.Views;

public sealed partial class ClipboardFlyout
{
    private void AddPasteAsItems(MenuFlyout menu, ClipItemViewModel item)
    {
        if (item.Kind == ClipKind.Image || !item.CanViewText || item.Kind == ClipKind.Files)
        {
            return;
        }

        var submenu = new MenuFlyoutSubItem { Text = UiText.Translate("Paste as"), Icon = new FontIcon { Glyph = "\uE77F" } };
        if (item.CanTidy)
        {
            var tidy = PasteAsItem(UiText.Translate("Tidy"), item, TextTransform.Tidy);
            tidy.KeyboardAcceleratorTextOverride = KeyHint(PanelShortcuts.Tidy) ?? string.Empty;
            submenu.Items.Add(tidy);
        }

        submenu.Items.Add(PasteAsItem(UiText.Translate("Trim"), item, TextTransform.Trim));
        submenu.Items.Add(PasteAsItem(UiText.Translate("UPPERCASE"), item, TextTransform.UpperCase));
        submenu.Items.Add(PasteAsItem(UiText.Translate("lowercase"), item, TextTransform.LowerCase));
        submenu.Items.Add(PasteAsItem(UiText.Translate("Title Case"), item, TextTransform.TitleCase));
        submenu.Items.Add(PasteAsItem(UiText.Translate("Join lines"), item, TextTransform.JoinLines));
        submenu.Items.Add(PasteAsItem(UiText.Translate("Pretty-print JSON"), item, TextTransform.PrettyJson));
        submenu.Items.Add(PasteAsItem(UiText.Translate("Decode URL"), item, TextTransform.DecodeUrl));
        menu.Items.Add(submenu);
    }

    private void AddCopyItems(MenuFlyout menu, ClipItemViewModel item)
    {
        menu.Items.Add(MenuItem(UiText.Translate("Copy only"), "\uE8C8", KeyHint(PanelShortcuts.CopyOnly), () => _ = PasteItemAsync(item, plainText: false, paste: false)));
        if (item.CanTidy)
        {
            menu.Items.Add(MenuItem(UiText.Translate("Copy tidy"), "\uE8C8", KeyHint(PanelShortcuts.CopyTidy), () => _ = CopyTidyCardAsync(item)));
        }
        else if (item.CanReadPictureText)
        {
            menu.Items.Add(MenuItem(UiText.Translate("Copy text"), "\uE8A5", KeyHint(PanelShortcuts.CopyTidy), () => _ = CopyTidyCardAsync(item)));
            menu.Items.Add(MenuItem(UiText.Translate("Copy text as read"), "\uE8A5", null, () => _ = CopyPictureTextAsync(item, asRead: true)));
        }
    }

    private MenuFlyoutItem PasteAsItem(string text, ClipItemViewModel item, TextTransform transform)
    {
        var entry = new MenuFlyoutItem { Text = text };
        entry.Click += (_, _) => _ = PasteAsAsync(item, transform);
        return entry;
    }

    private async Task PasteAsAsync(ClipItemViewModel item, TextTransform transform)
    {
        string? text = await ReadCardTextAsync(item);
        if (string.IsNullOrEmpty(text))
        {
            ShowFileProblem(UiText.Translate("This item has no text to paste."));
        }
        else if (!TextTransforms.TryApply(transform, text, out var result))
        {
            ShowFileProblem(UiText.Translate("That text is not valid JSON, so nothing was pasted."));
        }
        else
        {
            await controller.PasteTextAsync(result, text);
        }
    }

    private async Task<string?> ReadCardTextAsync(ClipItemViewModel item)
    {
        try
        {
            return await controller.GetEntryPlainTextAsync(item.Id);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn($"Reading the text of entry {item.Id} failed ({ex.GetType().Name}: {ex.Message}).");
            return null;
        }
    }

    private async Task TidyCardAsync(ClipItemViewModel item)
    {
        if (item.CanTidy)
        {
            await PasteAsAsync(item, TextTransform.Tidy);
        }
        else if (item.CanReadPictureText)
        {
            ShowReadingProgress(item);
            if (await controller.PastePictureTextAsync(item.Entry) is { } problem)
            {
                ShowFileProblem(problem);
            }
        }
    }

    private void ShowReadingProgress(ClipItemViewModel item)
    {
        if (item.Entry.PictureText is null)
        {
            ShowFileProblem(PictureTextResult.ReadingMessage());
        }
    }

    private async Task CopyTidyCardAsync(ClipItemViewModel item)
    {
        if (item.CanReadPictureText)
        {
            await CopyPictureTextAsync(item, asRead: false);
            return;
        }

        if (!item.CanTidy)
        {
            return;
        }

        string? text = await ReadCardTextAsync(item);
        if (string.IsNullOrEmpty(text) || TextTransforms.Tidy(text) is not { Length: > 0 } tidy)
        {
            ShowFileProblem(UiText.Translate("This item has no text to paste."));
        }
        else if (await controller.CopyTextAsync(tidy, text) is { } problem)
        {
            ShowFileProblem(problem);
        }
    }

    private async Task CopyPictureTextAsync(ClipItemViewModel item, bool asRead)
    {
        ShowReadingProgress(item);
        if (await controller.CopyPictureTextAsync(item.Entry, asRead) is { } problem)
        {
            ShowFileProblem(problem);
        }
    }
}
