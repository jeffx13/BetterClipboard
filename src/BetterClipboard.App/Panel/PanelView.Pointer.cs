using BetterClipboard.Core.Input;
using BetterClipboard.Windows.Input;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace BetterClipboard.App.Panel;

/// <summary>The mouse, pen and finger: choosing items, and moving the panel by any empty spot.</summary>
public sealed partial class PanelView
{
    private const double MouseDragStart = 4;
    private const double TouchDragStart = 10;

    private WindowDragTracker? drag;
    private uint dragPointer;

    /// <summary>The mouse selects what it is over, but only once it really moved: rows also move under a resting mouse.</summary>
    internal void OnPointerOver(PanelItem item)
    {
        if (openPopups == 0 && !List.HasSeveralSelected && ScreenPointer.Cursor() is { } cursor && pointerGate.Observe(cursor.X, cursor.Y) && List.Selected != item)
        {
            List.Select(item);
        }
    }

    internal void OnItemClicked(PanelItem item)
    {
        var held = KeyboardInput.GetHeldModifiers();
        if ((held & HotkeyModifiers.Control) != 0)
        {
            List.Toggle(item);
        }
        else if ((held & HotkeyModifiers.Shift) != 0)
        {
            List.ExtendTo(item);
        }
        else
        {
            List.Select(item);
            _ = PasteAsync(item, plainText: false);
        }
    }

    private void IgnorePointerUntilItMoves()
    {
        if (ScreenPointer.Cursor() is { } cursor)
        {
            pointerGate.Suspend(cursor.X, cursor.Y, thresholdPixels: 3);
        }
    }

    private void InitializeDragging()
    {
        Root.AddHandler(PointerPressedEvent, new PointerEventHandler(Root_PointerPressed), handledEventsToo: true);
        Root.PointerMoved += Root_PointerMoved;
        Root.PointerReleased += Root_PointerEnded;
        Root.PointerCanceled += Root_PointerEnded;
        Root.PointerCaptureLost += Root_PointerEnded;
        SearchBox.AddHandler(PointerPressedEvent, new PointerEventHandler(SearchBox_PointerPressed), handledEventsToo: true);
    }

    private void SearchBox_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        steering = false;
        window.TakeKeyboard();
    }

    private void Root_PointerPressed(object sender, PointerRoutedEventArgs e)
    {
        bool mouse = e.Pointer.PointerDeviceType == PointerDeviceType.Mouse;
        if (drag is not null || !IsEmptySpot(e.OriginalSource as DependencyObject, mouse)
            || (mouse && !e.GetCurrentPoint(Root).Properties.IsLeftButtonPressed)
            || OnScreen(e) is not { } pointer || !Root.CapturePointer(e.Pointer))
        {
            return;
        }

        drag = new WindowDragTracker((int)Math.Round((mouse ? MouseDragStart : TouchDragStart) * XamlRoot.RasterizationScale));
        dragPointer = e.Pointer.PointerId;
        drag.Begin(pointer, new ScreenPoint(window.AppWindow.Position.X, window.AppWindow.Position.Y));
    }

    private void Root_PointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (drag is not null && e.Pointer.PointerId == dragPointer && OnScreen(e) is { } pointer && drag.Update(pointer) is { } next)
        {
            window.AppWindow.Move(new(next.X, next.Y));
        }
    }

    private void Root_PointerEnded(object sender, PointerRoutedEventArgs e)
    {
        if (drag is not null && e.Pointer.PointerId == dragPointer)
        {
            drag = null;
            Root.ReleasePointerCaptures();
            FocusSearch();
        }
    }

    /// <summary>A finger on the list scrolls it; the mouse may take hold of the panel there too.</summary>
    private bool IsEmptySpot(DependencyObject? pressed, bool mouse)
    {
        for (var element = pressed; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (element == Root)
            {
                return true;
            }

            if (element is ButtonBase or TextBox or SelectorItem or RangeBase or Thumb || (element is ListViewBase && !mouse))
            {
                return false;
            }
        }

        return false;
    }

    private static ScreenPoint? OnScreen(PointerRoutedEventArgs e) => e.Pointer.PointerDeviceType == PointerDeviceType.Mouse
        ? ScreenPointer.Cursor()
        : ScreenPointer.TryGetPointer(e.Pointer.PointerId, out var point) ? point : null;
}
