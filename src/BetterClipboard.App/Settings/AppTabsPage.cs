using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Presentation;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BetterClipboard.App.Settings;

public sealed partial class AppTabsPage : SettingsPage
{
    private readonly List<(AppList List, SettingsRow Row)> rows = [];
    private readonly MenuFlyout stored = new();
    private readonly DropDownButton delete;

    public AppTabsPage(AppController app)
        : base(app)
    {
        Intro(UiText.Translate("Each one adds a list of its own to the panel, in the “…” menu."));
        foreach (var list in Lists())
        {
            rows.Add((list, Switch(StoredText.SwitchTitleOf(list.Source), list.Note, list.IsOn, list.Switch)));
        }

        Group(null, [.. rows.Select(r => r.Row)]);
        delete = new DropDownButton { Content = UiText.Translate("Choose a list"), Flyout = stored };
        Group(UiText.Translate("Clean up"), new SettingsRow(UiText.Translate("Delete what a list stored"), UiText.Translate("The other app's own files stay as they are."), delete));
    }

    public override void Refresh()
    {
        base.Refresh();
        foreach (var (list, row) in rows)
        {
            row.Note = list.IsOn(Current) && App.ListProblem(list.Source) is { } problem ? problem : list.Note;
        }

        Run(ShowStoredAsync);
    }

    private static AppList[] Lists() =>
    [
        new(StoredSource.Snipping, UiText.Translate("Every screenshot Windows saves."), s => s.ImportWindowsScreenshots, (s, on) => s with { ImportWindowsScreenshots = on }),
        new(StoredSource.RunHistory, UiText.Translate("The commands you type into Win+R."), s => s.RecordRunHistory, (s, on) => s with { RecordRunHistory = on }),
        new(StoredSource.Everything, UiText.Translate("Files and folders you open from Everything."), s => s.ShowEverythingTab, (s, on) => s with { ShowEverythingTab = on }),
        new(StoredSource.ShareX, UiText.Translate("Every screenshot ShareX saves."), s => s.ImportShareXScreenshots, (s, on) => s with { ImportShareXScreenshots = on }),
        new(StoredSource.ClaudeCode, UiText.Translate("What you typed into Claude Code."), s => s.KeepClaudeCodePrompts, (s, on) => s with { KeepClaudeCodePrompts = on }),
        new(StoredSource.Codex, UiText.Translate("What you typed into Codex."), s => s.KeepCodexPrompts, (s, on) => s with { KeepCodexPrompts = on }),
        new(StoredSource.NotepadPlusPlusTabs, UiText.Translate("The text of tabs you have not saved."), s => s.KeepNotepadPlusPlusTabs, (s, on) => s with { KeepNotepadPlusPlusTabs = on }),
        new(StoredSource.NotepadPlusPlusFiles, UiText.Translate("The paths of the files you open."), s => s.RecordNotepadPlusPlusFiles, (s, on) => s with { RecordNotepadPlusPlusFiles = on }),
        new(StoredSource.PowerShell, UiText.Translate("The commands you typed."), s => s.ShowPowerShellTab, (s, on) => s with { ShowPowerShellTab = on }),
        new(StoredSource.Cmd, UiText.Translate("The commands you typed into its open windows."), s => s.ShowCmdTab, (s, on) => s with { ShowCmdTab = on }),
    ];

    private async Task ShowStoredAsync()
    {
        var counts = await App.History.CountStoredAsync();
        stored.Items.Clear();
        foreach (var (list, _) in rows)
        {
            if (counts[list.Source] is { Count: > 0 } parts)
            {
                var item = new MenuFlyoutItem { Text = $"{StoredText.SwitchTitleOf(list.Source)} ({parts.Sum(part => part.Count):N0})" };
                item.Click += (_, _) => Run(() => DeleteStoredAsync(list, parts));
                stored.Items.Add(item);
            }
        }

        delete.IsEnabled = stored.Items.Count > 0;
    }

    private async Task DeleteStoredAsync(AppList list, IReadOnlyList<StoredCount> stored)
    {
        string name = StoredText.SwitchTitleOf(list.Source);
        var parts = stored.Select(part => (part.Part, Tick: new CheckBox { Content = $"{StoredText.LabelOf(part.Part.Id)} ({part.Count:N0})", IsChecked = part.Part.SelectedByDefault })).ToList();
        var turnOff = new CheckBox { Content = UiText.Format($"Also turn off “{name}”"), Visibility = list.IsOn(Current) ? Visibility.Visible : Visibility.Collapsed };
        var content = new StackPanel { Spacing = 4 };
        foreach (var (_, tick) in parts)
        {
            content.Children.Add(tick);
        }

        content.Children.Add(new TextBlock { Text = StoredText.NoteOf(list.Source), Style = (Style)Application.Current.Resources["NoteTextStyle"], Margin = new Thickness(0, 8, 0, 8) });
        content.Children.Add(turnOff);
        if (!await AskAsync(UiText.Format($"Delete what “{name}” stored?"), content, UiText.Translate("Delete")))
        {
            return;
        }

        if (turnOff.IsChecked == true)
        {
            App.Settings.Update(s => list.Switch(s, false));
        }

        await App.DeleteStoredAsync([.. parts.Where(p => p.Tick.IsChecked == true).Select(p => p.Part)]);
        await ShowStoredAsync();
    }

    private sealed record AppList(StoredSource Source, string Note, Func<AppSettings, bool> IsOn, Func<AppSettings, bool, AppSettings> Switch);
}
