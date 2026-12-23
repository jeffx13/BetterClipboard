using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Settings;
using BetterClipboard.Windows.Shell;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace BetterClipboard.App.Settings;

public sealed partial class GeneralPage : SettingsPage
{
    private static readonly (FlyoutPlacement, bool)[] Places =
    [
        (FlyoutPlacement.NearCaret, false),
        (FlyoutPlacement.NearCursor, false),
        (FlyoutPlacement.CenterScreen, false),
        (FlyoutPlacement.CenterScreen, true),
    ];

    private readonly Button openKeys = new();
    private readonly ComboBox fonts = new() { MinWidth = 150 };

    public GeneralPage(AppController app, Action<string> goTo)
        : base(app)
    {
        openKeys.Click += (_, _) => goTo("Shortcuts");
        Group(
            null,
            new SettingsRow(UiText.Translate("Open BetterClipboard with"), null, openKeys),
            Choice(
                UiText.Translate("Open the panel"),
                null,
                Places,
                PlaceName,
                s => (s.Placement, s.Placement == FlyoutPlacement.CenterScreen && s.CenterOnMainScreen),
                (s, place) => s with { Placement = place.Item1, CenterOnMainScreen = place.Item2 }),
            Switch(UiText.Translate("Start with Windows"), null, () => StartupRegistration.IsEnabled(AppController.ExecutablePath), on => Run(() => StartWithWindowsAsync(on))));
        Group(
            UiText.Translate("Look"),
            Choice(UiText.Translate("Theme"), null, Enum.GetValues<AppTheme>(), ThemeName, s => s.Theme, (s, theme) => s with { Theme = theme }),
            Choice(UiText.Translate("Language"), null, [UiText.SystemSelection, .. UiText.Languages.Select(l => l.Tag)], LanguageName, s => s.InterfaceLanguage, (s, tag) => s with { InterfaceLanguage = tag }),
            Choice(UiText.Translate("Lines per item"), null, [1, 2, 3, 4, 5, 6, 8, 10, 15, 20, 30, 40], lines => $"{lines:N0}", s => s.LinesPerCard, (s, lines) => s with { LinesPerCard = lines }),
            new SettingsRow(UiText.Translate("Font for code and commands"), null, fonts),
            Switch(UiText.Translate("Pinned items first"), null, s => s.PinnedOnTop, (s, on) => s with { PinnedOnTop = on }),
            Switch(UiText.Translate("Always open in All"), UiText.Translate("Off: the panel opens in the tab you used last."), s => s.AlwaysOpenInAll, (s, on) => s with { AlwaysOpenInAll = on }),
            Switch(UiText.Translate("Large picture on hover"), UiText.Translate("Rest the pointer on a picture to see all of it."), s => s.PeekPicturesOnHover, (s, on) => s with { PeekPicturesOnHover = on }));
        Group(
            UiText.Translate("Pasting"),
            Switch(UiText.Translate("Paste after choosing an item"), UiText.Translate("Off: only copies it."), s => s.PasteOnSelect, (s, on) => s with { PasteOnSelect = on }),
            Switch(UiText.Translate("Move pasted items to the top"), null, s => s.MoveToTopOnPaste, (s, on) => s with { MoveToTopOnPaste = on }),
            Switch(UiText.Translate("Leave the keyboard with your app"), UiText.Translate("The text you edit stays active while the panel is open. Turn it off to search with a Chinese or Japanese input method."), s => s.LeaveFocusInApp, (s, on) => s with { LeaveFocusInApp = on }));
        Run(ListFontsAsync);
    }

    public override void Refresh()
    {
        base.Refresh();
        string keys = string.Join(", ", Current.OpenHotkeys);
        openKeys.Content = keys;
        AutomationProperties.SetName(openKeys, UiText.Format($"Open BetterClipboard with: {keys}"));
    }

    private static string PlaceName((FlyoutPlacement Place, bool OnMainScreen) choice) => choice switch
    {
        (FlyoutPlacement.NearCaret, _) => UiText.Translate("Next to the text cursor"),
        (FlyoutPlacement.NearCursor, _) => UiText.Translate("Next to the mouse"),
        (_, true) => UiText.Translate("Center of the main screen"),
        _ => UiText.Translate("Center of the current screen"),
    };

    private static string ThemeName(AppTheme theme) => theme switch
    {
        AppTheme.Light => UiText.Translate("Light"),
        AppTheme.Dark => UiText.Translate("Dark"),
        _ => UiText.Translate("Same as Windows"),
    };

    private static string LanguageName(string tag) =>
        UiText.Languages.FirstOrDefault(l => l.Tag == tag)?.Name ?? UiText.Translate("Same as Windows");

    private async Task StartWithWindowsAsync(bool on)
    {
        await Task.Run(() => StartupRegistration.SetEnabled(on, AppController.ExecutablePath));
        Refresh();
    }

    private async Task ListFontsAsync()
    {
        var installed = await Task.Run(CodeFonts.Installed);
        string usual = AppController.UsualCodeFont;
        string normal = UiText.Format($"{usual} (normal)");
        string? now = Current.CodeFont;
        List<string?> names = [null, .. installed.Where(name => name != usual)];
        if (!names.Contains(now, StringComparer.OrdinalIgnoreCase))
        {
            names.Insert(1, now);
        }

        fonts.ItemsSource = names.Select(name => name ?? normal).ToList();
        fonts.SelectedIndex = names.FindIndex(name => string.Equals(name, now, StringComparison.OrdinalIgnoreCase));
        fonts.SelectionChanged += (_, _) => App.Settings.Update(s => s with { CodeFont = names[fonts.SelectedIndex] });
    }
}
