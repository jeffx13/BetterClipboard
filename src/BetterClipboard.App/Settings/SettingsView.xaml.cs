using BetterClipboard.Core.Localization;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace BetterClipboard.App.Settings;

/// <summary>The pages of Settings beside their list. Only the page shown exists.</summary>
public sealed partial class SettingsView : UserControl
{
    /// <summary>For the icon before a page's name, and the margins.</summary>
    private const double RoomBesideName = 78;

    private readonly AppController app;
    private readonly nint window;
    private SettingsPage? page;

    internal SettingsView(AppController app, nint window)
    {
        this.app = app;
        this.window = window;
        InitializeComponent();
        Pages.OpenPaneLength = Math.Max(190, WidestName() + RoomBesideName);
        app.SettingsApplied += OnSettingsApplied;
        app.HotkeysChanged += OnSettingsApplied;
        app.ForgottenChanged += OnSettingsApplied;
    }

    internal string Page => (Pages.SelectedItem as NavigationViewItem)?.Tag as string ?? SettingsWindow.GeneralPage;

    internal void Open(string name) =>
        Pages.SelectedItem = Pages.MenuItems.OfType<NavigationViewItem>().First(item => item.Tag as string == name);

    internal void Release()
    {
        page?.Leave();
        app.SettingsApplied -= OnSettingsApplied;
        app.HotkeysChanged -= OnSettingsApplied;
        app.ForgottenChanged -= OnSettingsApplied;
    }

    private void Pages_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        page?.Leave();
        page = Page switch
        {
            SettingsWindow.HistoryPage => new HistoryPage(app, window),
            "Privacy" => new PrivacyPage(app),
            "Shortcuts" => new ShortcutsPage(app, window),
            "Apps" => new AppTabsPage(app),
            "About" => new AboutPage(app),
            _ => new GeneralPage(app, Open),
        };
        Heading.Text = (string)((NavigationViewItem)Pages.SelectedItem).Content;
        Holder.Content = page;
        Scroller.ChangeView(null, 0, null, disableAnimation: true);
        Refresh();
    }

    /// <summary>The list of pages does not grow with their names, which are longer in some languages.</summary>
    private double WidestName() => Pages.MenuItems.OfType<NavigationViewItem>().Max(item =>
    {
        var name = new TextBlock { Text = (string)item.Content };
        name.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return name.DesiredSize.Width;
    });

    private void OnSettingsApplied(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        Problem.IsOpen = app.Settings.SaveProblem is not null;
        Problem.Message = app.Settings.SaveProblem is { } reason ? UiText.Format($"The settings could not be saved, so changes last only until BetterClipboard exits: {reason}") : string.Empty;
        page?.Refresh();
    }
}
