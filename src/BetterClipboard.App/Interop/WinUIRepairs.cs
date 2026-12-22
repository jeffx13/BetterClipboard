using Microsoft.UI.Xaml;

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
}
