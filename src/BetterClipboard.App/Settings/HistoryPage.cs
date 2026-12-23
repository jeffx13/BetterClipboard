using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Shell;
using Microsoft.UI.Xaml.Controls;

namespace BetterClipboard.App.Settings;

public sealed partial class HistoryPage : SettingsPage
{
    private static readonly int[] Sizes = [256, 512, 1024, 2048, 4096, 8192, 16_384, 32_768, 65_536, 0];
    private static readonly int[] Ages = [1, 7, 30, 90, 180, 365, 0];

    private readonly nint window;
    private readonly SettingsRow size;
    private readonly SettingsRow import;

    internal HistoryPage(AppController app, nint window)
        : base(app)
    {
        this.window = window;
        Group(
            null,
            Switch(UiText.Translate("Pause recording"), null, s => s.IsCapturePaused, (s, on) => s with { IsCapturePaused = on }),
            Switch(UiText.Translate("Record pictures"), null, s => s.CaptureImages, (s, on) => s with { CaptureImages = on }),
            Switch(UiText.Translate("Record files"), UiText.Translate("Their paths, not their contents."), s => s.CaptureFiles, (s, on) => s with { CaptureFiles = on }),
            Switch(UiText.Translate("Trim copied text"), UiText.Translate("Removes blank lines and spaces around it."), s => s.TrimCopiedText, (s, on) => s with { TrimCopiedText = on }),
            Switch(UiText.Translate("Search inside pictures"), UiText.Translate("Windows reads the text in them in the background."), s => s.SearchPictureText, (s, on) => s with { SearchPictureText = on }),
            Switch(UiText.Translate("Keep every format"), UiText.Translate("Office and design programs then paste exactly what you copied. Takes much more space."), s => s.PreserveAllFormats, (s, on) => s with { PreserveAllFormats = on }));
        size = Choice(UiText.Translate("Keep up to"), null, Sizes, SizeName, s => s.MaxTotalSizeMB, (s, limit) => s with { MaxTotalSizeMB = limit }, limit => MayShrinkAsync(Current.RetentionDays, limit));
        Group(
            UiText.Translate("Space"),
            size,
            Choice(UiText.Translate("Keep items for"), null, Ages, AgeName, s => s.RetentionDays, (s, days) => s with { RetentionDays = days }, days => MayShrinkAsync(days, Current.MaxTotalSizeMB)));
        import = new SettingsRow(UiText.Translate("Import from Windows"), null, Button(UiText.Translate("Import now"), ImportFromWindowsAsync));
        Group(
            UiText.Translate("Windows' own clipboard history"),
            WindowsHistoryRow(),
            Switch(UiText.Translate("Import from it at every start"), null, s => s.ImportWindowsHistoryOnStartup, (s, on) => s with { ImportWindowsHistoryOnStartup = on }),
            import);
        Group(
            UiText.Translate("Backup and cleaning"),
            new SettingsRow(
                BackupTitle,
                UiText.Translate("One file, protected by a password, to keep or to take to another PC."),
                Button(UiText.Translate("Export…"), ExportAsync),
                Button(UiText.Translate("Import…"), ImportAsync)),
            new SettingsRow(UiText.Translate("Clear history"), UiText.Translate("Keeps pinned and grouped items."), Button(UiText.Translate("Clear…"), ClearAsync)));
    }

    public override void Refresh()
    {
        base.Refresh();
        Run(ShowUseAsync);
    }

    private static string SizeName(int megabytes) => megabytes == 0 ? UiText.Translate("No limit") : ByteSizeText.Format(megabytes * 1024L * 1024);

    private static string AgeName(int days) => days == 0 ? UiText.Translate("Forever") : UiText.Plural(days, $"{days:N0} day", $"{days:N0} days");

    private async Task ShowUseAsync() => size.Note = HistoryLimitsText.Used(await App.History.GetRetentionStatsAsync());

    /// <summary>A smaller limit deletes at once what is beyond it, so the user hears first how much that is.</summary>
    private async Task<bool> MayShrinkAsync(int days, int megabytes)
    {
        int beyond = await App.History.CountBeyondAsync(RetentionPolicy.From(days, megabytes));
        return beyond == 0 || await AskAsync(
            UiText.Plural(beyond, $"Delete {beyond:N0} item?", $"Delete {beyond:N0} items?"),
            UiText.Translate("What is beyond the new limit is deleted for good."),
            UiText.Translate("Delete"));
    }

    private SettingsRow WindowsHistoryRow()
    {
        bool blocked = WindowsClipboardSettings.IsWindowsHistoryBlockedByPolicy();
        var row = Switch(
            UiText.Translate("Let Windows keep its own"),
            blocked ? UiText.Translate("Turned off by your organization.") : UiText.Translate("Up to 25 items, until the PC restarts. BetterClipboard does not need it."),
            () => !blocked && WindowsClipboardSettings.IsWindowsHistoryEnabled() == true,
            on => Run(async () =>
            {
                await Task.Run(() => WindowsClipboardSettings.SetWindowsHistoryEnabled(on));
                Refresh();
            }));
        if (blocked)
        {
            row.Disable();
        }

        return row;
    }

    private async Task ImportFromWindowsAsync()
    {
        import.Note = UiText.Translate("Importing…");
        import.Note = await App.ImportWindowsHistoryAsync();
    }

    private async Task ClearAsync()
    {
        var stats = await App.History.GetStatsAsync();
        long kept = stats.PinnedCount + stats.GroupedCount;
        var everything = new CheckBox { Content = UiText.Translate("Pinned and grouped items too"), IsEnabled = kept > 0 };
        var warning = new TextBlock { TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap };
        everything.Click += (_, _) => Run(WarnAsync);
        await WarnAsync();
        var content = new StackPanel { Spacing = 12 };
        content.Children.Add(warning);
        content.Children.Add(everything);
        if (await AskAsync(UiText.Translate("Clear clipboard history?"), content, UiText.Translate("Clear")))
        {
            await App.History.ClearAsync(includePinned: everything.IsChecked == true);
            await ShowUseAsync();
        }

        async Task WarnAsync()
        {
            string files = ScreenshotFilesText.WillMove(await App.History.CountScreenshotFilesAsync(includePinned: everything.IsChecked == true));
            warning.Text = $"{UiText.Translate("The items are deleted for good.")} {files}".TrimEnd();
        }
    }
}
