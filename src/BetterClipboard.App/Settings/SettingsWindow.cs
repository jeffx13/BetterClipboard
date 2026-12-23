using BetterClipboard.App.Interop;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Settings;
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

    private readonly AppController app;
    private readonly SettingsView view;
    private bool shown;

    public SettingsWindow(AppController app)
    {
        this.app = app;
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
            KeepPlace();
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
            var last = app.Settings.Current.SettingsPlace;
            var (workArea, scale) = MonitorLookup.FromPoint(last is null ? ScreenPointer.Cursor() ?? default : new ScreenPoint(last.CenterX, last.CenterY));
            var middle = new WindowPlace((workArea.Left + workArea.Right) / 2, (workArea.Top + workArea.Bottom) / 2, DefaultWidth, DefaultHeight);
            var bounds = FlyoutPositioner.Framed(last ?? middle, workArea, scale);
            AppWindow.MoveTo(new RectInt32(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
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

    private void KeepPlace()
    {
        var (corner, size) = (AppWindow.Position, AppWindow.Size);
        double scale = MonitorLookup.FromWindow(Handle).Scale;
        var place = new WindowPlace(corner.X + (size.Width / 2), corner.Y + (size.Height / 2), size.Width / scale, size.Height / scale);
        if (AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Restored } && place != app.Settings.Current.SettingsPlace)
        {
            app.Settings.Update(s => s with { SettingsPlace = place });
        }
    }

    private void ColorTitleBar() =>
        AppWindow.TitleBar.PreferredTheme = view.ActualTheme == ElementTheme.Light ? TitleBarTheme.Light : TitleBarTheme.Dark;
}
