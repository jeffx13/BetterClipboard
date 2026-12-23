using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;

namespace BetterClipboard.App.Settings;

/// <summary>Pinned and grouped items in a file: to another PC, or as a backup.</summary>
public sealed partial class HistoryPage
{
    private const string Extension = ".bcpin";

    private static string BackupTitle => UiText.Translate("Pinned and grouped items");

    private async Task ExportAsync()
    {
        var stats = await App.History.GetStatsAsync();
        if (stats.PinnedCount + stats.GroupedCount == 0)
        {
            await TellAsync(BackupTitle, UiText.Translate("There are none, so there is nothing to export."));
            return;
        }

        if (await AskForPasswordAsync(UiText.Translate("Protect the file with a password"), isNew: true) is not { } password)
        {
            return;
        }

        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = "BetterClipboard" };
        picker.FileTypeChoices.Add(BackupTitle, [Extension]);
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window);
        if (await picker.PickSaveFileAsync() is not { } file)
        {
            return;
        }

        try
        {
            int count = await App.History.ExportPinnedAsync(file.Path, password);
            await TellAsync(BackupTitle, UiText.Plural(count, $"Exported {count:N0} item.", $"Exported {count:N0} items."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await TellFailureAsync(ex);
        }
    }

    private async Task ImportAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(Extension);
        picker.FileTypeFilter.Add("*");
        WinRT.Interop.InitializeWithWindow.Initialize(picker, window);
        if (await picker.PickSingleFileAsync() is not { } file
            || await AskForPasswordAsync(UiText.Translate("Password of the file"), isNew: false) is not { } password)
        {
            return;
        }

        try
        {
            var result = await App.History.ImportPinnedAsync(file.Path, password);
            var parts = new List<string> { UiText.Plural(result.Added, $"Imported {result.Added:N0} item.", $"Imported {result.Added:N0} items.") };
            if (result.Updated > 0)
            {
                parts.Add(UiText.Plural(result.Updated, $"{result.Updated:N0} item the history holds already got its pin, title or groups from the file.", $"{result.Updated:N0} items the history holds already got their pin, title or groups from the file."));
            }

            if (result.Skipped > 0)
            {
                parts.Add(UiText.Plural(result.Skipped, $"{result.Skipped:N0} item the history already holds was skipped.", $"{result.Skipped:N0} items the history already holds were skipped."));
            }

            if (result.Forgotten > 0)
            {
                parts.Add(UiText.Plural(result.Forgotten, $"{result.Forgotten:N0} item was left out: you had it forgotten forever.", $"{result.Forgotten:N0} items were left out: you had them forgotten forever."));
            }

            await TellAsync(BackupTitle, UiText.JoinLine(" ", parts));
            await ShowUseAsync();
        }
        catch (Exception ex) when (ex is PinnedTransferException or IOException or UnauthorizedAccessException)
        {
            await TellFailureAsync(ex);
        }
    }

    private Task TellFailureAsync(Exception ex)
    {
        AppLog.Warn($"{ex.GetType().Name} with an export file.");
        return TellAsync(BackupTitle, ex switch
        {
            PinnedTransferException { Error: PinnedTransferError.NotAnExport } => UiText.Translate("The file was not exported by BetterClipboard. Nothing was imported."),
            PinnedTransferException { Error: PinnedTransferError.UnsupportedVersion } => UiText.Translate("The file was written by a newer version of BetterClipboard. Nothing was imported."),
            PinnedTransferException { Error: PinnedTransferError.Damaged } => UiText.Translate("The file is cut short or damaged. Nothing was imported."),
            PinnedTransferException => UiText.Translate("The password is wrong, or the file was changed. Nothing was imported."),
            _ => UiText.Format($"The file could not be used: {ex.Message}"),
        });
    }

    private async Task<string?> AskForPasswordAsync(string title, bool isNew)
    {
        var first = new PasswordBox { Header = UiText.Translate("Password"), MinWidth = 280 };
        var second = new PasswordBox { Header = UiText.Translate("Password again"), MinWidth = 280 };
        var problem = new InfoBar { Severity = InfoBarSeverity.Error, IsClosable = false };
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(first);
        if (isNew)
        {
            content.Children.Insert(0, new TextBlock { Text = UiText.Translate("You need this password to import the file. It cannot be recovered."), TextWrapping = TextWrapping.Wrap });
            content.Children.Add(second);
        }

        content.Children.Add(problem);
        var dialog = new ContentDialog
        {
            Title = title,
            Content = content,
            PrimaryButtonText = UiText.Translate("Continue"),
            CloseButtonText = UiText.Translate("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            problem.Message = first.Password.Length == 0 ? UiText.Translate("Type a password.")
                : isNew && first.Password != second.Password ? UiText.Translate("The two passwords differ.")
                : string.Empty;
            args.Cancel = problem.IsOpen = problem.Message.Length > 0;
        };
        return await ShowAsync(dialog) == ContentDialogResult.Primary ? first.Password : null;
    }
}
