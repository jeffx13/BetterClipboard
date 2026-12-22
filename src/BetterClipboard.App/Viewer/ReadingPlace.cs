using BetterClipboard.App.Interop;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml.Controls;

namespace BetterClipboard.App.Viewer;

internal static class ReadingPlace
{
    /// <summary>Lays the text of a box out anew, for another size, and goes back to the line that was at the top.</summary>
    public static void KeepPlace(this Control box, Action change)
    {
        var plain = box as TextBox;
        var rich = (box as RichEditBox)?.Document;
        int length = plain?.Text.Length ?? rich!.GetRange(0, int.MaxValue).EndPosition;
        if (length == 0 || box.Descendant<ScrollViewer>() is not { } scroller)
        {
            change();
            return;
        }

        int first = 0;
        for (int last = length - 1; first < last;)
        {
            int middle = first + ((last - first) / 2);
            if (Down(middle) < scroller.VerticalOffset - 1)
            {
                first = middle + 1;
            }
            else
            {
                last = middle;
            }
        }

        int start = plain?.SelectionStart ?? rich!.Selection.StartPosition;
        int end = plain is null ? rich!.Selection.EndPosition : start + plain.SelectionLength;
        bool shown = Down(start) > scroller.VerticalOffset - 1 && Down(end) < scroller.VerticalOffset + scroller.ViewportHeight;
        change();

        // The box scrolls to its caret a moment later, wherever that is.
        (start, end) = shown ? (start, end) : (first, first);
        plain?.Select(start, end - start);
        rich?.Selection.SetRange(start, end);
        box.UpdateLayout();
        scroller.ChangeView(null, Down(first), null, disableAnimation: true);

        double Down(int position) => Top(position) - Top(0);

        double Top(int position)
        {
            position = Math.Min(position, length - 1);
            if (plain is not null)
            {
                return plain.GetRectFromCharacterIndex(position, trailingEdge: false).Y;
            }

            rich!.GetRange(position, position).GetPoint(
                HorizontalCharacterAlignment.Left, VerticalCharacterAlignment.Top, PointOptions.ClientCoordinates | PointOptions.AllowOffClient, out var point);
            return point.Y;
        }
    }
}
