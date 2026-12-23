using BetterClipboard.Core.Settings;

namespace BetterClipboard.Windows.Input;

/// <summary>Where the panel and the Settings window open, in physical pixels.</summary>
public static class FlyoutPositioner
{
    private const int CaretInset = 16;

    /// <summary>A window with a frame has edges for resizing that nobody sees; they may be outside the screen.</summary>
    private const double InvisibleEdge = 8;

    public static ScreenPoint ChooseScreen(FlyoutPlacement placement, bool centerOnMainScreen, ForegroundContext context)
    {
        return placement switch
        {
            // Every coordinate counts from the main screen's top left corner.
            FlyoutPlacement.CenterScreen when centerOnMainScreen => default,
            FlyoutPlacement.NearCaret when context.Caret is { } caret => new ScreenPoint(caret.Left, caret.Bottom),
            _ => context.Cursor,
        };
    }

    /// <summary>It goes above them when there is no room below, and never leaves the work area, which also limits its size.</summary>
    public static ScreenRect Place(FlyoutPlacement placement, ForegroundContext context, ScreenRect workArea, int width, int height, int gap)
    {
        width = Math.Min(width, workArea.Width);
        height = Math.Min(height, workArea.Height);
        int left, top;
        if (placement == FlyoutPlacement.CenterScreen)
        {
            left = workArea.Left + ((workArea.Width - width) / 2);
            top = workArea.Top + ((workArea.Height - height) / 2);
        }
        else
        {
            var anchor = placement == FlyoutPlacement.NearCaret && context.Caret is { } caret
                ? caret
                : new ScreenRect(context.Cursor.X, context.Cursor.Y, context.Cursor.X + 1, context.Cursor.Y + 1);
            left = anchor.Left - CaretInset;
            top = anchor.Bottom + gap;
            if (top + height > workArea.Bottom && anchor.Top - gap - height >= workArea.Top)
            {
                top = anchor.Top - gap - height;
            }
        }

        left = Math.Clamp(left, workArea.Left, workArea.Right - width);
        top = Math.Clamp(top, workArea.Top, workArea.Bottom - height);
        return new ScreenRect(left, top, left + width, top + height);
    }

    /// <summary>A window with a frame at its place, moved onto the screen where that has changed since.</summary>
    public static ScreenRect Framed(WindowPlace place, ScreenRect workArea, double scale)
    {
        int edge = (int)Math.Round(InvisibleEdge * scale);
        int width = Math.Min((int)Math.Round(place.Width * scale), workArea.Width + (2 * edge));
        int height = Math.Min((int)Math.Round(place.Height * scale), workArea.Height + edge);
        int left = Math.Clamp(place.CenterX - (width / 2), workArea.Left - edge, workArea.Right + edge - width);
        int top = Math.Clamp(place.CenterY - (height / 2), workArea.Top, workArea.Bottom + edge - height);
        return new ScreenRect(left, top, left + width, top + height);
    }

    /// <summary>
    /// Beside something no window can cover, level with its top, on the side with more room and as narrow as that room asks for.
    /// Null when not even <paramref name="minWidth"/> fits.
    /// </summary>
    public static ScreenRect? Beside(ScreenRect surface, ScreenRect workArea, int width, int height, int minWidth, int gap)
    {
        int roomLeft = surface.Left - gap - workArea.Left;
        int roomRight = workArea.Right - surface.Right - gap;
        int room = Math.Max(roomLeft, roomRight);
        if (room < minWidth)
        {
            return null;
        }

        width = Math.Min(width, room);
        height = Math.Min(height, workArea.Height);
        int left = roomRight >= roomLeft ? surface.Right + gap : surface.Left - gap - width;
        int top = Math.Clamp(surface.Top, workArea.Top, workArea.Bottom - height);
        return new ScreenRect(left, top, left + width, top + height);
    }
}
