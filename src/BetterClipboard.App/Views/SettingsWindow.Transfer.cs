using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;

namespace BetterClipboard.App.Views;

public sealed partial class SettingsWindow
{
    private const string TransferExtension = ".bcpin";

    private bool transferOpen;

    private async void ExportPinned_Click(object sender, RoutedEventArgs e) =>
        await RunTransferAsync(UiText.Translate("Export pinned…"), "Exporting", ExportPinnedAsync);

    private async void ImportPinned_Click(object sender, RoutedEventArgs e) =>
        await RunTransferAsync(UiText.Translate("Import…"), "Importing", ImportPinnedAsync);

    private async Task RunTransferAsync(string title, string verb, Func<Task> transfer)
    {
        if (transferOpen)
        {
            return;
        }

        transferOpen = true;
        try
        {
            await transfer();
        }
        catch (Exception ex) when (ex is PinnedTransferException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"{verb} the pinned items failed: {ex.GetType().Name}.");
            await ShowTransferMessageAsync(title, TransferFailureText(ex));
        }
        catch (Exception ex)
        {
            AppLog.Warn($"{verb} the pinned items failed: {ex.Message}");
        }
        finally
        {
            transferOpen = false;
        }
    }

    private async Task ExportPinnedAsync()
    {
        if (await AskTransferPasswordAsync(UiText.Translate("Protect the file with a password"), confirm: true) is not { } password)
        {
            return;
        }

        var picker = new FileSavePicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary, SuggestedFileName = "BetterClipboard pinned" };
        picker.FileTypeChoices.Add(UiText.Translate("Pinned items"), [TransferExtension]);
        InitializeWithWindow.Initialize(picker, hwnd);
        if (await picker.PickSaveFileAsync() is not { } file)
        {
            return;
        }

        int count = await controller.History.ExportPinnedAsync(file.Path, password);
        if (count == 0)
        {
            await file.DeleteAsync();
        }

        await ShowTransferMessageAsync(
            UiText.Translate("Export pinned…"),
            count == 0
                ? UiText.Translate("Nothing is pinned, so there is nothing to export.")
                : UiText.Plural(count, $"Exported {count:N0} pinned item.", $"Exported {count:N0} pinned items."));
    }

    private async Task ImportPinnedAsync()
    {
        var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.DocumentsLibrary };
        picker.FileTypeFilter.Add(TransferExtension);
        picker.FileTypeFilter.Add("*");
        InitializeWithWindow.Initialize(picker, hwnd);
        if (await picker.PickSingleFileAsync() is not { } file
            || await AskTransferPasswordAsync(UiText.Translate("Password of the file"), confirm: false) is not { } password)
        {
            return;
        }

        var result = await controller.History.ImportPinnedAsync(file.Path, password);
        string text = UiText.Plural(result.Added, $"Imported {result.Added:N0} pinned item.", $"Imported {result.Added:N0} pinned items.");
        if (result.Updated > 0)
        {
            text = UiText.JoinLine(" ", [text, UiText.Plural(result.Updated, $"{result.Updated:N0} item the history holds already got its pin, title or groups from the file.", $"{result.Updated:N0} items the history holds already got their pin, title or groups from the file.")]);
        }

        if (result.Skipped > 0)
        {
            text = UiText.JoinLine(" ", [text, UiText.Plural(result.Skipped, $"{result.Skipped:N0} item the history already holds was skipped.", $"{result.Skipped:N0} items the history already holds were skipped.")]);
        }

        await ShowTransferMessageAsync(UiText.Translate("Import…"), text);
        await ViewModel.RefreshStatsAsync();
    }

    private async Task<string?> AskTransferPasswordAsync(string title, bool confirm)
    {
        var first = new PasswordBox { Header = UiText.Translate("Password"), MinWidth = 280 };
        var second = new PasswordBox { Header = UiText.Translate("Password again"), MinWidth = 280 };
        var problem = new TextBlock
        {
            Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["SystemFillColorCriticalBrush"],
            TextWrapping = TextWrapping.Wrap,
            Visibility = Visibility.Collapsed,
        };
        var panel = new StackPanel { Spacing = 12 };
        if (confirm)
        {
            panel.Children.Add(new TextBlock { Text = UiText.Translate("You need this password to import the file. It cannot be recovered."), TextWrapping = TextWrapping.Wrap });
        }

        panel.Children.Add(first);
        if (confirm)
        {
            panel.Children.Add(second);
        }

        panel.Children.Add(problem);
        var dialog = new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = title,
            Content = panel,
            PrimaryButtonText = UiText.Translate("Continue"),
            CloseButtonText = UiText.Translate("Cancel"),
            DefaultButton = ContentDialogButton.Primary,
            RequestedTheme = Root.ActualTheme,
        };
        dialog.PrimaryButtonClick += (_, args) =>
        {
            string? message = first.Password.Length == 0
                ? UiText.Translate("Type a password.")
                : confirm && first.Password != second.Password ? UiText.Translate("The two passwords differ.") : null;
            if (message is not null)
            {
                problem.Text = message;
                problem.Visibility = Visibility.Visible;
                args.Cancel = true;
            }
        };

        return await dialog.ShowAsync() == ContentDialogResult.Primary ? first.Password : null;
    }

    private async Task ShowTransferMessageAsync(string title, string message) =>
        await new ContentDialog
        {
            XamlRoot = Root.XamlRoot,
            Title = title,
            Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            CloseButtonText = UiText.Translate("Close"),
            RequestedTheme = Root.ActualTheme,
        }.ShowAsync();

    private static string TransferFailureText(Exception ex) => ex switch
    {
        PinnedTransferException { Error: PinnedTransferError.NoPassword } => UiText.Translate("Type a password."),
        PinnedTransferException { Error: PinnedTransferError.NotAnExport } => UiText.Translate("The file is not an export of pinned items. Nothing was imported."),
        PinnedTransferException { Error: PinnedTransferError.UnsupportedVersion } => UiText.Translate("The file was written by a newer version of BetterClipboard. Nothing was imported."),
        PinnedTransferException { Error: PinnedTransferError.Damaged } => UiText.Translate("The file is cut short or damaged. Nothing was imported."),
        PinnedTransferException => UiText.Translate("The password is wrong, or the file was changed. Nothing was imported."),
        _ => UiText.Format($"The file could not be used: {ex.Message}"),
    };
}
