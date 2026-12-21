using System.Runtime.InteropServices;

namespace BetterClipboard.App.Interop;

internal static partial class WindowInterop
{
    private const uint WM_NCLBUTTONDOWN = 0x00A1;
    private const nint HTCAPTION = 2;

    public static void BeginCaptionDrag(nint hwnd)
    {
        _ = ReleaseCapture();
        _ = SendMessage(hwnd, WM_NCLBUTTONDOWN, HTCAPTION, 0);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ReleaseCapture();

    [LibraryImport("user32.dll", EntryPoint = "SendMessageW")]
    private static partial nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    public static partial uint GetDoubleClickTime();
}
