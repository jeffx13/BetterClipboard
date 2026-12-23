using BetterClipboard.App.Interop;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace BetterClipboard.App.Viewer;

/// <summary>Where a box of text, plain or formatted, is scrolled to.</summary>
internal static class ReadingPlace
{
    /// <summary>A formatted box rounds the place of a line and the place it is scrolled to each its own way.</summary>
    private const double Rounding = 2;

    /// <summary>Selects a part of the text and brings it into view, which a box does by itself only with the keyboard in it.</summary>
    public static void SelectAndShow(this Control box, int start, int length)
    {
        Select(box, start, start + length);
        box.UpdateLayout();
        if (box.Descendant<ScrollViewer>() is { ViewportHeight: > 0 } scroller)
        {
            var place = PlaceOf(box, start);
            scroller.ChangeView(
                Offset(place.Left, place.Left, scroller.HorizontalOffset, scroller.ViewportWidth),
                Offset(place.Top, place.Bottom, scroller.VerticalOffset, scroller.ViewportHeight),
                null,
                disableAnimation: true);
            return;
        }

        // The window is not on the screen yet.
        box.SizeChanged += ShowThen;

        void ShowThen(object sender, SizeChangedEventArgs e)
        {
            box.SizeChanged -= ShowThen;
            box.DispatcherQueue.TryEnqueueGuarded(() =>
            {
                var (from, to) = SelectionOf(box);
                box.SelectAndShow(from, to - from);
            });
        }

        // With a third of the view before it, so that one sees where it stands.
        static double? Offset(double near, double far, double from, double room) =>
            near >= from - Rounding && far <= from + room ? null : Math.Max(0, near - (room / 3));
    }

    /// <summary>Lays the text of a box out anew, for another size, and goes back to the line that was at the top.</summary>
    public static void KeepPlace(this Control box, Action change)
    {
        int length = LengthOf(box);
        if (length == 0 || box.Descendant<ScrollViewer>() is not { } scroller)
        {
            change();
            return;
        }

        int first = 0;
        for (int last = length - 1; first < last;)
        {
            int middle = first + ((last - first) / 2);
            if (PlaceOf(box, middle).Top < scroller.VerticalOffset - Rounding)
            {
                first = middle + 1;
            }
            else
            {
                last = middle;
            }
        }

        var (start, end) = SelectionOf(box);
        bool shown = PlaceOf(box, start).Top >= scroller.VerticalOffset - Rounding && PlaceOf(box, end).Top < scroller.VerticalOffset + scroller.ViewportHeight;
        change();

        // The box scrolls to its caret a moment later, wherever that is.
        (start, end) = shown ? (start, end) : (first, first);
        Select(box, start, end);
        box.UpdateLayout();
        scroller.ChangeView(null, PlaceOf(box, first).Top, null, disableAnimation: true);
    }

    private static int LengthOf(Control box) =>
        box is TextBox plain ? plain.Text.Length : ((RichEditBox)box).Document.GetRange(0, int.MaxValue).EndPosition;

    private static (int Start, int End) SelectionOf(Control box) => box is TextBox plain
        ? (plain.SelectionStart, plain.SelectionStart + plain.SelectionLength)
        : (((RichEditBox)box).Document.Selection.StartPosition, ((RichEditBox)box).Document.Selection.EndPosition);

    private static void Select(Control box, int start, int end)
    {
        if (box is TextBox plain)
        {
            plain.Select(start, end - start);
        }
        else
        {
            ((RichEditBox)box).Document.Selection.SetRange(start, end);
        }
    }

    /// <summary>The place of a letter, measured from the first one.</summary>
    private static Rect PlaceOf(Control box, int position)
    {
        var (origin, place) = (InBox(0), InBox(Math.Clamp(position, 0, Math.Max(0, LengthOf(box) - 1))));
        return new Rect(place.X - origin.X, place.Y - origin.Y, place.Width, place.Height);

        Rect InBox(int letter)
        {
            if (box is TextBox plain)
            {
                return plain.GetRectFromCharacterIndex(letter, trailingEdge: false);
            }

            var range = ((RichEditBox)box).Document.GetRange(letter, letter);
            range.GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Top, PointOptions.ClientCoordinates | PointOptions.AllowOffClient, out var top);
            range.GetPoint(HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Bottom, PointOptions.ClientCoordinates | PointOptions.AllowOffClient, out var bottom);
            return new Rect(top, bottom);
        }
    }
}
