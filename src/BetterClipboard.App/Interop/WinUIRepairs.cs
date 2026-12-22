using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace BetterClipboard.App.Interop;

/// <summary>What WinUI leaves to the app.</summary>
internal static class WinUIRepairs
{
    /// <summary>
    /// Runs once the window closes. A handler that is still on a closed window keeps it in memory for ever, with everything it
    /// showed. This one takes itself off; <paramref name="act"/> does it for all the others.
    /// </summary>
    public static void OnceClosed(this Window window, Action act)
    {
        window.Closed += OnClosed;

        void OnClosed(object sender, WindowEventArgs args)
        {
            window.Closed -= OnClosed;
            act();
        }
    }

    /// <summary>
    /// Keeps the keyboard in <paramref name="view"/>. A click on something that takes none, such as a tooltip, would give it to the
    /// scroll viewer that WinUI puts around a window's content, and no key would reach the view any more.
    /// </summary>
    public static void KeepKeyboard(this FrameworkElement view) => view.LosingFocus += (_, args) =>
    {
        for (var around = VisualTreeHelper.GetParent(view); around is not null; around = VisualTreeHelper.GetParent(around))
        {
            if (around == args.NewFocusedElement)
            {
                args.TryCancel();
                return;
            }
        }
    };

    /// <summary>The first part of that kind inside a control.</summary>
    public static T? Descendant<T>(this DependencyObject root)
        where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if ((child as T ?? child.Descendant<T>()) is { } found)
            {
                return found;
            }
        }

        return null;
    }
}
