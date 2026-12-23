using BetterClipboard.App.Interop;
using BetterClipboard.App.Localization;
using BetterClipboard.App.Panel;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Presentation;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.Graphics;
using Windows.System;
using Windows.UI.Core;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;

namespace BetterClipboard.App.Viewer;

/// <param name="Encoded">The picture as a file: PNG or bitmap.</param>
/// <param name="Ground">What its see-through parts need behind them.</param>
public sealed record FloatPicture(int Width, int Height, byte[] Encoded, Brush? Ground = null);

/// <summary>An item that stays on the screen above the other windows until it is closed.</summary>
public sealed partial class FloatWindow : Window
{
    private const double TextMargin = 12;
    private const double CloseRoom = 34;
    private static readonly TimeSpan NoteTime = TimeSpan.FromSeconds(2);

    private readonly AppController app;
    private readonly Func<Task<string?>> copy;
    private readonly nint handle;
    private readonly FloatRect bounds;
    private readonly double scale;
    private readonly WindowHook hook;
    private readonly UserControl root = new() { IsTabStop = true, UseSystemFocusVisuals = false };
    private readonly Grid viewport = new();
    private readonly DoubleClickTracker clicks = new(6);
    private readonly CompositeTransform zoomed = new();
    private readonly Image? picture;
    private readonly ToolTip note = new() { Placement = PlacementMode.Bottom };
    private readonly DispatcherQueueTimer noteTimer;
    private double zoom = 1;
    private Point? dragged;
    private bool closed;

    /// <param name="copy">Copies the item; gives back what went wrong.</param>
    public FloatWindow(AppController app, string? text, bool isCode, FloatPicture? shown, Func<Task<string?>> copy, FloatRect workArea, double scale, FloatRect anchor, int alreadyOpen)
    {
        this.app = app;
        this.copy = copy;
        this.scale = scale;
        handle = WinRT.Interop.WindowNative.GetWindowHandle(this);
        Title = "BetterClipboard";
        AppWindow.SetIcon(AppController.IconPath);
        WindowInterop.HideFromTaskbar(AppWindow);
        var presenter = OverlappedPresenter.Create();
        presenter.SetBorderAndTitleBar(true, false);
        presenter.IsAlwaysOnTop = true;
        presenter.IsMaximizable = false;
        presenter.IsMinimizable = false;
        AppWindow.SetPresenter(presenter);
        SystemBackdrop = new MicaBackdrop();
        noteTimer = DispatcherQueue.CreateTimer();
        noteTimer.Interval = NoteTime;
        noteTimer.IsRepeating = false;
        noteTimer.Tick += (_, _) => UiCallbacks.Run(PutNoteAway);

        root.Content = viewport;
        Content = root;
        app.ApplyTheme(root);
        (int Width, int Height) size;
        if (shown is null)
        {
            size = ShowText(text ?? string.Empty, isCode, workArea);
        }
        else
        {
            picture = new Image { Stretch = Stretch.Uniform, RenderTransform = zoomed };
            viewport.Background = shown.Ground;
            viewport.Children.Add(picture);
            root.PointerWheelChanged += OnPointerWheelChanged;
            root.PointerMoved += OnPointerMoved;
            root.PointerReleased += (_, _) => dragged = null;
            root.PointerCaptureLost += (_, _) => dragged = null;
            size = FloatLayout.PictureSize(shown.Width, shown.Height, workArea, scale);
            _ = LoadPictureAsync(shown.Encoded);
        }

        bounds = FloatLayout.Place(workArea, anchor, size.Width, size.Height, alreadyOpen, scale);
        AddCloseButton();
        hook = new WindowHook(handle, windowScale =>
        {
            var (width, height) = FloatLayout.MinimumPixels(windowScale);
            return (width + AppWindow.Size.Width - AppWindow.ClientSize.Width, height + AppWindow.Size.Height - AppWindow.ClientSize.Height);
        });
        root.PointerPressed += OnPointerPressed;
        root.RightTapped += OnRightTapped;
        root.KeyDown += OnKeyDown;
        root.KeepKeyboard();
        viewport.SizeChanged += OnViewportSizeChanged;
        Activated += OnActivated;
        this.OnceClosed(() =>
        {
            closed = true;
            noteTimer.Stop();
            Activated -= OnActivated;
        });
    }

    public void Present()
    {
        AppWindow.Move(new PointInt32(bounds.Left, bounds.Top));
        AppWindow.ResizeClient(new SizeInt32(bounds.Width, bounds.Height));

        // WinUI adds the height of a title bar, which this window does not have.
        AppWindow.Resize(new SizeInt32(AppWindow.Size.Width, AppWindow.Size.Height + bounds.Height - AppWindow.ClientSize.Height));
        AppWindow.Move(new PointInt32(bounds.Left, bounds.Top));
        AppWindow.Show(false);
    }

    public void ApplyLook()
    {
        if (!closed)
        {
            app.ApplyTheme(root);
        }
    }

    private void AddCloseButton()
    {
        var close = new Button
        {
            Style = (Style)Application.Current.Resources["SolidButtonStyle"],
            Margin = new Thickness(0, 4, 4, 0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Top,
            Content = new FontIcon { Glyph = "\uE711", FontSize = 11 },
        };
        string name = UiText.Translate("Close");
        AutomationProperties.SetName(close, name);
        ToolTipService.SetToolTip(close, $"{name} (Esc)");
        close.Click += (_, _) => Close();
        close.PointerPressed += (_, e) => e.Handled = true;
        viewport.Children.Add(close);
    }

    // Text

    private (int Width, int Height) ShowText(string text, bool isCode, FloatRect workArea)
    {
        var (start, cut) = FloatLayout.LimitText(text);
        var content = new StackPanel { Margin = new Thickness(TextMargin, TextMargin, CloseRoom, TextMargin), Spacing = 8 };
        var block = new TextBlock { Text = start, TextWrapping = TextWrapping.Wrap, FontFamily = isCode ? app.CodeFont : FontFamily.XamlAutoFontFamily };
        block.SetCodeDirection(isCode);
        content.Children.Add(block);
        if (cut)
        {
            content.Children.Add(new TextBlock { Text = UiText.Translate("The text is long: only its beginning is shown."), TextWrapping = TextWrapping.Wrap, Opacity = 0.7 });
        }

        viewport.Children.Add(new ScrollViewer { Content = content });
        content.Measure(new Size(FloatLayout.MaxTextWidth(workArea) / scale, double.PositiveInfinity));
        return FloatLayout.TextSize(content.DesiredSize.Width * scale, content.DesiredSize.Height * scale, workArea, scale);
    }

    // Picture

    private async Task LoadPictureAsync(byte[] encoded)
    {
        var bitmap = await PanelView.ReadBitmapAsync(encoded);
        if (!closed)
        {
            picture!.Source = bitmap;
            if (bitmap is null)
            {
                viewport.Children.Insert(0, new TextBlock
                {
                    Text = UiText.Translate("The picture could not be shown."),
                    Margin = new Thickness(TextMargin),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextWrapping = TextWrapping.Wrap,
                });
            }
        }
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(viewport);
        double next = FloatLayout.ZoomStep(zoom, point.Properties.MouseWheelDelta);
        double x = FloatLayout.ZoomAround(zoomed.TranslateX, zoom, next, point.Position.X);
        double y = FloatLayout.ZoomAround(zoomed.TranslateY, zoom, next, point.Position.Y);
        zoom = next;
        ApplyZoom(x, y);
        e.Handled = true;
    }

    private void ResetZoom()
    {
        zoom = 1;
        ApplyZoom(0, 0);
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (dragged is { } from)
        {
            var now = e.GetCurrentPoint(root).Position;
            dragged = now;
            clicks.Cancel();
            ApplyZoom(zoomed.TranslateX + now.X - from.X, zoomed.TranslateY + now.Y - from.Y);
        }
    }

    private void ApplyZoom(double x, double y)
    {
        zoomed.ScaleX = zoomed.ScaleY = zoom;
        zoomed.TranslateX = FloatLayout.ConstrainOffset(x, viewport.ActualWidth, zoom);
        zoomed.TranslateY = FloatLayout.ConstrainOffset(y, viewport.ActualHeight, zoom);
    }

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        viewport.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        ApplyZoom(zoomed.TranslateX, zoomed.TranslateY);
    }

    // Moving, copying and closing

    private void OnActivated(object sender, Microsoft.UI.Xaml.WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState != WindowActivationState.Deactivated)
        {
            root.Focus(FocusState.Programmatic);
        }
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(root);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        e.Handled = true;
        root.Focus(FocusState.Pointer);
        if (clicks.Press(Environment.TickCount64, point.Position.X, point.Position.Y, WindowInterop.GetDoubleClickTime()))
        {
            Close();
            return;
        }

        // A picture larger than its window is moved inside it. With Ctrl the window moves all the same.
        if (zoom > 1 && !IsControlDown)
        {
            dragged = point.Position;
            root.CapturePointer(e.Pointer);
            return;
        }

        var before = AppWindow.Position;
        WindowInterop.BeginCaptionDrag(handle);
        if (!closed && AppWindow.Position != before)
        {
            clicks.Cancel();
        }
    }

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        Add(UiText.Translate("Copy"), "\uE8C8", "Ctrl+C", () => _ = CopyAsync());
        if (zoom != 1)
        {
            Add(UiText.Translate("Fit to the window"), "\uE9A6", "Ctrl+0", ResetZoom);
        }

        Add(UiText.Translate("Close"), "\uE711", "Esc", Close);
        menu.ShowAt(root, new FlyoutShowOptions { Position = e.GetPosition(root) });
        e.Handled = true;

        void Add(string name, string glyph, string keys, Action act)
        {
            var item = new MenuFlyoutItem { Text = name, Icon = new FontIcon { Glyph = glyph }, KeyboardAcceleratorTextOverride = keys };
            item.Click += (_, _) => act();
            menu.Items.Add(item);
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        e.Handled = true;
        switch (e.Key)
        {
            case VirtualKey.Escape:
                Close();
                break;
            case VirtualKey.C when IsControlDown:
                _ = CopyAsync();
                break;
            case VirtualKey.Number0 or VirtualKey.NumberPad0 when IsControlDown:
                ResetZoom();
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    private static bool IsControlDown => InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down);

    private async Task CopyAsync() => Tell(await copy() ?? UiText.Translate("Copied"));

    /// <summary>Says something for a moment under the window, where it covers nothing of the item. The next message takes its place.</summary>
    private void Tell(string text)
    {
        if (closed)
        {
            return;
        }

        note.Content = text;
        ToolTipService.SetToolTip(root, note);
        note.IsOpen = true;
        noteTimer.Stop();
        noteTimer.Start();
    }

    private void PutNoteAway()
    {
        note.IsOpen = false;
        ToolTipService.SetToolTip(root, null);
    }
}
