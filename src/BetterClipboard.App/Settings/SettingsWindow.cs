using BetterClipboard.App.Interop;
using BetterClipboard.Core.Localization;
using BetterClipboard.Windows.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;

namespace BetterClipboard.App.Settings;

public sealed partial class SettingsWindow : Window
{
    public const string GeneralPage = "General";
    public const string HistoryPage = "History";

    private const double DefaultWidth = 780;
    private const double DefaultHeight = 600;
    private const double MinWidth = 560;
    private const double MinHeight = 360;

    private readonly SettingsView view;
    private bool shown;

    public SettingsWindow(AppController app)
    {
        Title = UiText.Translate("BetterClipboard settings");
        Handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        AppWindow.SetIcon(AppController.IconPath);
        SystemBackdrop = new MicaBackdrop();
        view = new SettingsView(app, Handle);
        app.ApplyTheme(view);
        Content = view;
        ColorTitleBar();
        view.ActualThemeChanged += (_, _) => ColorTitleBar();
        app.SettingsApplied += OnSettingsApplied;
        this.OnceClosed(() =>
        {
            app.SettingsApplied -= OnSettingsApplied;
            view.Release();
        });

        void OnSettingsApplied(object? sender, EventArgs e) => app.ApplyTheme(view);
    }

    public string Page => view.Page;

    internal nint Handle { get; }

    internal SettingsView View => view;

    /// <param name="page">Which page to open; null for the one shown, or the first.</param>
    public void Present(string? page)
    {
        view.Open(page ?? view.Page);
        if (!shown)
        {
            shown = true;
            var (workArea, scale) = MonitorLookup.FromPoint(ScreenPointer.Cursor() ?? default);
            var size = new SizeInt32(
                Math.Min((int)Math.Round(DefaultWidth * scale), workArea.Width),
                Math.Min((int)Math.Round(DefaultHeight * scale), workArea.Height));
            AppWindow.MoveAndResize(new RectInt32(
                workArea.Left + ((workArea.Width - size.Width) / 2),
                workArea.Top + ((workArea.Height - size.Height) / 2),
                size.Width,
                size.Height));
            if (AppWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.PreferredMinimumWidth = (int)Math.Round(MinWidth * scale);
                presenter.PreferredMinimumHeight = (int)Math.Round(MinHeight * scale);
            }
        }

        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Minimized } minimized)
        {
            minimized.Restore();
        }

        Activate();
        ForegroundHelper.Activate(Handle);
    }

    private void ColorTitleBar() =>
        AppWindow.TitleBar.PreferredTheme = view.ActualTheme == ElementTheme.Light ? TitleBarTheme.Light : TitleBarTheme.Dark;
}
