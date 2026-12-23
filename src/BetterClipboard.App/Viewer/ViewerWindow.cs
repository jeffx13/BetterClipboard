using BetterClipboard.App.Interop;
using BetterClipboard.App.Panel;
using BetterClipboard.Windows.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;

namespace BetterClipboard.App.Viewer;

/// <summary>
/// The window of View and Edit. It belongs to the panel's window, so that it stays above it and leaves the screen with it.
/// It opens as large as its content needs, and is used again for the next item.
/// </summary>
public sealed partial class ViewerWindow : Window
{
    private const double Gap = 8;
    private const double MinWidth = 460;
    private const double MaxWidth = 620;
    private const double MinHeight = 186;
    private const double MaxHeight = 510;

    /// <summary>How much of the screen a picture may take.</summary>
    private const double PictureShare = 0.8;

    private readonly AppController app;
    private readonly PanelWindow panel;
    private readonly ViewerView view;
    private bool closing;
    private bool stepping;
    private bool sizedByHand;
    private SizeInt32 fitted;

    internal ViewerWindow(AppController app, PanelWindow panel)
    {
        this.app = app;
        this.panel = panel;
        Title = "BetterClipboard";
        Handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        WindowInterop.SetOwner(Handle, panel.Handle);
        var presenter = OverlappedPresenter.Create();
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        presenter.IsAlwaysOnTop = true;
        AppWindow.SetPresenter(presenter);
        AppWindow.SetIcon(AppController.IconPath);
        WindowInterop.HideFromTaskbar(AppWindow);
        SystemBackdrop = new MicaBackdrop();
        view = new ViewerView(app, this);
        app.ApplyTheme(view);
        Content = view;
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(view.TitleArea);
        panel.View.List.Loaded += _ =>
        {
            if (IsOpen)
            {
                view.UpdateSteps();
            }
        };
        AppWindow.Closing += (_, args) => UiCallbacks.Run(() =>
        {
            args.Cancel = !closing;
            CloseByUser();
        });
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                panel.CheckWhetherLeft();
            }
        };
    }

    internal nint Handle { get; }

    internal bool IsOpen { get; private set; }

    internal ViewerView View => view;

    internal async Task ShowAsync(PanelItem item, bool edit)
    {
        if (IsOpen)
        {
            view.Leave();
        }

        IsOpen = true;
        sizedByHand = false;
        view.ForgetSearch();
        await view.LoadAsync(item, edit, panel.View.List.Query);
        if (!IsOpen)
        {
            return;
        }

        AppWindow.MoveTo(Place(FitSize(panel.Handle)));
        fitted = AppWindow.Size;
        AppWindow.Show();
        Activate();
        ForegroundHelper.Activate(Handle);
        view.FocusContent();
    }

    /// <summary>Whether the panel's list has another item to show below this one, or above it.</summary>
    internal bool CanStep(int direction) => view.Item is { } item && panel.View.List.CanStep(item, direction, PanelView.CanView);

    /// <summary>Shows the next item of the panel's list, or the previous one. The panel selects it, too.</summary>
    internal async Task StepAsync(int direction)
    {
        if (stepping || view.Item is not { } item)
        {
            return;
        }

        stepping = true;
        try
        {
            if (await panel.View.List.StepAsync(item, direction, PanelView.CanView) is { } next && IsOpen)
            {
                view.Leave();
                await view.LoadAsync(next, edit: false, panel.View.List.Query);
                GrowToFit();
                if (IsOpen)
                {
                    view.FocusContent();
                }
            }
        }
        finally
        {
            stepping = false;
        }
    }

    /// <summary>Makes room for a text that grew or for another item, unless the user chose a size.</summary>
    internal void GrowToFit()
    {
        sizedByHand |= AppWindow.Size != fitted;
        if (!IsOpen || !AppWindow.IsVisible || sizedByHand)
        {
            return;
        }

        var size = FitSize(Handle);
        if (size.Height > fitted.Height || size.Width > fitted.Width)
        {
            AppWindow.MoveTo(OnScreen(Handle, AppWindow.Position, new SizeInt32(Math.Max(size.Width, fitted.Width), Math.Max(size.Height, fitted.Height))));
            fitted = AppWindow.Size;
        }
    }

    /// <param name="saved">The item an edit was saved in, which the panel selects then.</param>
    internal void CloseByUser(long? saved = null)
    {
        if (IsOpen)
        {
            PutAway();
            panel.ReturnFromViewer(saved);
        }
    }

    /// <summary>Leaves the screen. A text that was not saved is kept.</summary>
    internal void PutAway()
    {
        if (IsOpen)
        {
            IsOpen = false;
            view.Leave();
            AppWindow.Hide();
        }
    }

    internal void ApplySettings() => view.ApplySettings();

    internal void CloseForExit()
    {
        closing = true;
        IsOpen = false;
        view.Release();
        Close();
    }

    /// <param name="near">A window on the screen it is meant for.</param>
    private SizeInt32 FitSize(nint near)
    {
        var (workArea, scale) = MonitorLookup.FromWindow(near);
        double wide = workArea.Width / scale;
        double high = workArea.Height / scale;
        double widest = Math.Min(wide, view.IsPicture ? wide * PictureShare : MaxWidth);
        double highest = Math.Min(high, view.IsPicture ? high * PictureShare : MaxHeight);
        var size = view.Measure(Math.Min(MinWidth, widest), widest, highest);
        double height = Math.Clamp(size.Height, Math.Min(MinHeight, highest), highest);
        return new SizeInt32((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(height * scale));
    }

    /// <summary>Beside the panel where there is room, otherwise over the middle of it.</summary>
    private RectInt32 Place(SizeInt32 size)
    {
        var (workArea, scale) = MonitorLookup.FromWindow(panel.Handle);
        int gap = (int)Math.Round(Gap * scale);
        var (corner, own) = (panel.AppWindow.Position, panel.AppWindow.Size);
        int x = corner.X + own.Width + gap + size.Width <= workArea.Right ? corner.X + own.Width + gap
            : corner.X - gap - size.Width >= workArea.Left ? corner.X - gap - size.Width
            : corner.X + ((own.Width - size.Width) / 2);
        return OnScreen(panel.Handle, new PointInt32(x, corner.Y), size);
    }

    /// <summary>As close to a place as the edges of the screen allow.</summary>
    private static RectInt32 OnScreen(nint near, PointInt32 place, SizeInt32 size)
    {
        var (workArea, _) = MonitorLookup.FromWindow(near);
        return new RectInt32(
            Math.Clamp(place.X, workArea.Left, Math.Max(workArea.Left, workArea.Right - size.Width)),
            Math.Clamp(place.Y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - size.Height)),
            size.Width,
            size.Height);
    }
}
