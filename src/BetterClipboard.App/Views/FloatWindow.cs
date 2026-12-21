using BetterClipboard.App.Interop;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Presentation;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Storage.Streams;
using Windows.System;
using WinRT.Interop;

namespace BetterClipboard.App.Views;

public sealed class FloatWindow : Window
{
    private const double TextMargin = 12;

    private readonly AppController controller;
    private readonly Func<Task> copy;
    private readonly nint hwnd;
    private readonly UserControl root = new() { IsTabStop = true };
    private readonly Grid viewport = new();
    private readonly Button closeButton = new()
    {
        Width = 24,
        Height = 24,
        Padding = new Thickness(0),
        Margin = new Thickness(0, 4, 4, 0),
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Top,
        CornerRadius = new CornerRadius(4),
        Background = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0x99, 0x20, 0x20, 0x20)),
        Content = new FontIcon { Glyph = "\uE711", FontSize = 11, Foreground = new SolidColorBrush(global::Windows.UI.Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)) },
        Visibility = Visibility.Collapsed,
    };
    private readonly DoubleClickTracker clicks = new(6);
    private readonly CompositeTransform? zoomTransform;
    private readonly FloatPicture? source;
    private readonly Image? pictureView;
    private readonly FloatRect bounds;
    private readonly double scale;
    private readonly WindowSizeHook? sizeHook;
    private double zoom = 1;
    private int decodedWidth;
    private bool decoding;
    private bool closed;

    public FloatWindow(AppController controller, string? text, FloatPicture? picture, Func<Task> copy, FloatRect workArea, double scale, FloatRect anchor, int alreadyOpen)
    {
        this.controller = controller;
        this.copy = copy;
        this.scale = scale;
        hwnd = WindowNative.GetWindowHandle(this);
        Title = "BetterClipboard";
        AppWindow.SetIcon(AppController.IconPath);

        var frame = (Border)XamlReader.Load(
            "<Border xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' BorderThickness='1' " +
            "Background='{ThemeResource SolidBackgroundFillColorBaseBrush}' BorderBrush='{ThemeResource SurfaceStrokeColorDefaultBrush}'/>");
        root.Content = frame;
        frame.Child = viewport;
        Content = root;
        controller.ApplyTheme(root);

        (int Width, int Height) size;
        if (text is not null)
        {
            size = ShowText(text, workArea);
        }
        else
        {
            source = picture;
            size = FloatLayout.PictureSize(picture!.Width, picture.Height, workArea, scale);
            (zoomTransform, pictureView) = ShowPicture(picture);
        }

        bounds = FloatLayout.Place(workArea, anchor, size.Width, size.Height, alreadyOpen, scale);
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(true, false);
            presenter.IsAlwaysOnTop = true;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
        }

        AppWindow.IsShownInSwitchers = false;
        ToolTipService.SetToolTip(closeButton, UiText.Translate("Close"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(closeButton, UiText.Translate("Close"));
        closeButton.Click += (_, _) => Close();
        closeButton.PointerPressed += (_, e) => e.Handled = true;
        viewport.Children.Add(closeButton);
        sizeHook = CreateSizeHook();
        root.PointerPressed += OnPointerPressed;
        root.PointerEntered += OnPointerOver;
        root.PointerMoved += OnPointerOver;
        root.PointerExited += OnPointerOver;
        root.RightTapped += OnRightTapped;
        root.KeyDown += OnKeyDown;
        viewport.SizeChanged += OnViewportSizeChanged;
        Activated += OnActivated;
        Closed += (_, _) =>
        {
            closed = true;
            sizeHook?.Dispose();
        };
    }

    public void Present()
    {
        if (closed)
        {
            return;
        }

        var origin = new PointInt32(bounds.Left, bounds.Top);
        AppWindow.Move(origin);
        AppWindow.ResizeClient(new SizeInt32(bounds.Width, bounds.Height));
        AppWindow.Move(origin);

        int extra = AppWindow.ClientSize.Height - bounds.Height;
        if (extra > 0)
        {
            AppWindow.Resize(new SizeInt32(AppWindow.Size.Width, AppWindow.Size.Height - extra));
        }

        AppWindow.Show(false);
    }

    public void ApplyTheme()
    {
        if (!closed)
        {
            controller.ApplyTheme(root);
        }
    }

    private WindowSizeHook? CreateSizeHook()
    {
        try
        {
            return new WindowSizeHook(hwnd, windowScale =>
            {
                var (width, height) = FloatLayout.MinimumPixels(windowScale);
                return (width + AppWindow.Size.Width - AppWindow.ClientSize.Width, height + AppWindow.Size.Height - AppWindow.ClientSize.Height);
            });
        }
        catch (Exception ex)
        {
            AppLog.Error("Limiting a floating clip's smallest size failed.", ex);
            return null;
        }
    }

    private void OnPointerOver(object sender, PointerRoutedEventArgs e)
    {
        var position = e.GetCurrentPoint(root).Position;
        bool inside = position.X >= 0 && position.Y >= 0 && position.X < root.ActualWidth && position.Y < root.ActualHeight;
        closeButton.Visibility = inside ? Visibility.Visible : Visibility.Collapsed;
    }

    private (int Width, int Height) ShowText(string text, FloatRect workArea)
    {
        var (shown, cut) = FloatLayout.LimitText(text);
        var block = new TextBlock
        {
            Text = shown,
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = false,
            FontFamily = new FontFamily(TextFonts.DefaultChain),
            Margin = new Thickness(TextMargin),
        };
        var content = new StackPanel();
        content.Children.Add(block);
        if (cut)
        {
            content.Children.Add(new TextBlock
            {
                Text = UiText.Translate("The text is long: only its beginning is shown."),
                TextWrapping = TextWrapping.Wrap,
                FontStyle = global::Windows.UI.Text.FontStyle.Italic,
                Opacity = 0.7,
                Margin = new Thickness(TextMargin, 0, TextMargin, TextMargin),
            });
        }

        viewport.Children.Add(new ScrollViewer
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        });

        double widest = (FloatLayout.MaxTextWidth(workArea) / scale) - 2;
        content.Measure(new Size(widest, double.PositiveInfinity));
        double width = (content.DesiredSize.Width + 2) * scale;
        double height = (content.DesiredSize.Height + 2) * scale;
        return FloatLayout.TextSize(width, height, workArea, scale);
    }

    private (CompositeTransform Transform, Image View) ShowPicture(FloatPicture picture)
    {
        var transform = new CompositeTransform();
        var view = new Image
        {
            Source = picture.Decoded,
            Stretch = Stretch.Uniform,
            RenderTransformOrigin = new Point(0, 0),
            RenderTransform = transform,
        };
        viewport.Children.Add(view);
        root.PointerWheelChanged += OnPointerWheelChanged;
        return (transform, view);
    }

    private void RequestDecode()
    {
        if (closed || decoding || source is not { Encoded: { } bytes } || pictureView is null)
        {
            return;
        }

        double pixels = root.XamlRoot?.RasterizationScale ?? scale;
        int wanted = FloatLayout.DecodeWidth(source.Width, source.Height, viewport.ActualWidth * pixels, viewport.ActualHeight * pixels, zoom);
        if (wanted > decodedWidth)
        {
            decoding = true;
            _ = DecodeAsync(bytes, wanted);
        }
    }

    private void ShowPictureFailure()
    {
        viewport.Children.Remove(pictureView);
        viewport.Children.Add(new TextBlock
        {
            Text = UiText.Translate("The picture could not be shown."),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(TextMargin),
            Opacity = 0.7,
        });
    }

    private async Task DecodeAsync(byte[] bytes, int width)
    {
        try
        {
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(bytes.AsBuffer());
            stream.Seek(0);
            var bitmap = new BitmapImage { DecodePixelWidth = width };
            await bitmap.SetSourceAsync(stream);
            if (!closed)
            {
                pictureView!.Source = bitmap;
                decodedWidth = width;
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Decoding a floating picture failed: {ex.Message}");
            if (decodedWidth == 0 && !closed)
            {
                ShowPictureFailure();
            }

            decodedWidth = int.MaxValue;
        }
        finally
        {
            decoding = false;
        }

        RequestDecode();
    }

    private void OnPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(root);
        if (!point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        root.Focus(FocusState.Pointer);
        e.Handled = true;
        if (clicks.Press(Environment.TickCount64, point.Position.X, point.Position.Y, WindowInterop.GetDoubleClickTime()))
        {
            Close();
            return;
        }

        // Blocks until the drag ends; a press that moved the window is not the first click of a double click.
        var before = AppWindow.Position;
        WindowInterop.BeginCaptionDrag(hwnd);
        if (!closed && AppWindow.Position != before)
        {
            clicks.Cancel();
        }
    }

    private void OnPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (zoomTransform is null || viewport.ActualWidth <= 0 || viewport.ActualHeight <= 0)
        {
            return;
        }

        int delta = e.GetCurrentPoint(root).Properties.MouseWheelDelta;
        double newZoom = FloatLayout.ZoomStep(zoom, delta);
        e.Handled = true;
        if (newZoom == zoom)
        {
            return;
        }

        var pointer = e.GetCurrentPoint(viewport).Position;
        double x = FloatLayout.ZoomAround(zoomTransform.TranslateX, zoom, newZoom, pointer.X);
        double y = FloatLayout.ZoomAround(zoomTransform.TranslateY, zoom, newZoom, pointer.Y);
        zoom = newZoom;
        ApplyZoom(zoomTransform, x, y);
        RequestDecode();
    }

    private void ApplyZoom(CompositeTransform transform, double x, double y)
    {
        transform.ScaleX = zoom;
        transform.ScaleY = zoom;
        transform.TranslateX = FloatLayout.ConstrainOffset(x, viewport.ActualWidth, zoom);
        transform.TranslateY = FloatLayout.ConstrainOffset(y, viewport.ActualHeight, zoom);
    }

    private void OnViewportSizeChanged(object sender, SizeChangedEventArgs e)
    {
        viewport.Clip = new RectangleGeometry { Rect = new Rect(0, 0, e.NewSize.Width, e.NewSize.Height) };
        if (zoomTransform is not null)
        {
            ApplyZoom(zoomTransform, zoomTransform.TranslateX, zoomTransform.TranslateY);
            RequestDecode();
        }
    }

    private void OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape)
        {
            e.Handled = true;
            Close();
        }
        else if (e.Key == VirtualKey.C && InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(global::Windows.UI.Core.CoreVirtualKeyStates.Down))
        {
            e.Handled = true;
            CopyClip();
        }
    }

    private void OnRightTapped(object sender, RightTappedRoutedEventArgs e)
    {
        var menu = new MenuFlyout();
        var copyItem = new MenuFlyoutItem { Text = UiText.Translate("Copy"), Icon = new FontIcon { Glyph = "\uE8C8" }, KeyboardAcceleratorTextOverride = "Ctrl+C" };
        copyItem.Click += (_, _) => CopyClip();
        var closeItem = new MenuFlyoutItem { Text = UiText.Translate("Close"), Icon = new FontIcon { Glyph = "\uE711" }, KeyboardAcceleratorTextOverride = "Esc" };
        closeItem.Click += (_, _) => Close();
        menu.Items.Add(copyItem);
        menu.Items.Add(closeItem);
        menu.ShowAt(root, new FlyoutShowOptions { Position = e.GetPosition(root) });
        e.Handled = true;
    }

    private void CopyClip() => _ = copy();

    private void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState != WindowActivationState.Deactivated)
        {
            root.Focus(FocusState.Programmatic);
        }
    }
}
