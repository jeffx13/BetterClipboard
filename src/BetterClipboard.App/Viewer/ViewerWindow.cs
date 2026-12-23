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
        await view.LoadAsync(item, edit, panel.View.List.Matcher);
        if (!IsOpen)
        {
            return;
        }

        var size = FitSize();
        var place = Place(size);
        AppWindow.MoveAndResize(new RectInt32(place.X, place.Y, size.Width, size.Height));
        fitted = AppWindow.Size;
        AppWindow.Show();
        Activate();
        ForegroundHelper.Activate(Handle);
        view.FocusContent();
    }

    /// <summary>Makes room for a text that grew, unless the user chose a size.</summary>
    internal void GrowToFit()
    {
        sizedByHand |= AppWindow.Size != fitted;
        if (!IsOpen || !AppWindow.IsVisible || sizedByHand)
        {
            return;
        }

        var size = FitSize();
        if (size.Height > fitted.Height || size.Width > fitted.Width)
        {
            AppWindow.Resize(new SizeInt32(Math.Max(size.Width, fitted.Width), Math.Max(size.Height, fitted.Height)));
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

    private SizeInt32 FitSize()
    {
        var (workArea, scale) = MonitorLookup.FromWindow(panel.Handle);
        double wide = workArea.Width / scale;
        double high = workArea.Height / scale;
        double widest = Math.Min(wide, view.IsPicture ? wide * PictureShare : MaxWidth);
        double highest = Math.Min(high, view.IsPicture ? high * PictureShare : MaxHeight);
        var size = view.Measure(Math.Min(MinWidth, widest), widest, highest);
        double height = Math.Clamp(size.Height, Math.Min(MinHeight, highest), highest);
        return new SizeInt32((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(height * scale));
    }

    /// <summary>Beside the panel where there is room, otherwise over the middle of it.</summary>
    private PointInt32 Place(SizeInt32 size)
    {
        var (workArea, scale) = MonitorLookup.FromWindow(panel.Handle);
        int gap = (int)Math.Round(Gap * scale);
        var (corner, own) = (panel.AppWindow.Position, panel.AppWindow.Size);
        int x = corner.X + own.Width + gap + size.Width <= workArea.Right ? corner.X + own.Width + gap
            : corner.X - gap - size.Width >= workArea.Left ? corner.X - gap - size.Width
            : corner.X + ((own.Width - size.Width) / 2);
        return new PointInt32(
            Math.Clamp(x, workArea.Left, Math.Max(workArea.Left, workArea.Right - size.Width)),
            Math.Clamp(corner.Y, workArea.Top, Math.Max(workArea.Top, workArea.Bottom - size.Height)));
    }
}
