using System.Runtime.InteropServices;
using BetterClipboard.Core.Diagnostics;

namespace BetterClipboard.App.Interop;

/// <summary>
/// Reads the messages of one of the app's windows for what WinUI leaves out: that the user finished a resize, who closes the
/// window, and a smallest size that follows the screen's scale. Create it on the window's thread and keep it as long as the
/// window: Windows holds only a pointer to its procedure.
/// </summary>
internal sealed partial class WindowHook
{
    private const uint WM_GETMINMAXINFO = 0x0024;
    private const uint WM_NCDESTROY = 0x0082;
    private const uint WM_SYSCOMMAND = 0x0112;
    private const uint WM_SIZING = 0x0214;
    private const uint WM_ENTERSIZEMOVE = 0x0231;
    private const uint WM_EXITSIZEMOVE = 0x0232;
    private const nint SC_CLOSE = 0xF060;
    private const nuint Id = 0xB0C5;

    private readonly nint window;
    private readonly Func<double, (int Width, int Height)> minimumSize;
    private readonly SubclassProc procedure;
    private bool resized;

    /// <param name="minimumSize">The smallest outer size in pixels at a scale; 1 is 96 DPI.</param>
    public WindowHook(nint window, Func<double, (int Width, int Height)> minimumSize)
    {
        this.window = window;
        this.minimumSize = minimumSize;
        procedure = OnMessage;
        if (!SetWindowSubclass(window, Marshal.GetFunctionPointerForDelegate(procedure), Id, 0))
        {
            AppLog.Warn($"A window's messages cannot be read (error {Marshal.GetLastPInvokeError()}).");
        }
    }

    /// <summary>The user let go of a border. Moving the window or resizing it in code does not count.</summary>
    public event Action? UserResized;

    /// <summary>
    /// Runs in place of closing when the user closes the window (Alt+F4, a screen reader). A close that arrives all the same
    /// comes from another program or from Windows.
    /// </summary>
    public Action? ClosedByUser { get; set; }

    private nint OnMessage(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data)
    {
        // The four low bits of a system command are Windows' own. Task Manager sends the same command from its process.
        if (message == WM_SYSCOMMAND && (wParam & 0xFFF0) == SC_CLOSE && ClosedByUser is { } closed && !InSendMessage())
        {
            UiCallbacks.Run(closed);
            return 0;
        }

        if (message == WM_NCDESTROY)
        {
            RemoveWindowSubclass(hwnd, Marshal.GetFunctionPointerForDelegate(procedure), Id);
        }

        nint result = DefSubclassProc(hwnd, message, wParam, lParam);
        switch (message)
        {
            case WM_GETMINMAXINFO:
                UiCallbacks.Run(() => RaiseMinimum(lParam));
                break;
            case WM_ENTERSIZEMOVE:
                resized = false;
                break;
            case WM_SIZING:
                resized = true;
                break;
            case WM_EXITSIZEMOVE when resized:
                resized = false;
                UiCallbacks.Run(() => UserResized?.Invoke());
                break;
        }

        return result;
    }

    private unsafe void RaiseMinimum(nint data)
    {
        var (width, height) = minimumSize(WindowInterop.GetScale(window));
        ref var smallest = ref ((MINMAXINFO*)data)->MinTrackSize;
        smallest = new POINT(Math.Max(smallest.X, width), Math.Max(smallest.Y, height));
    }

    private delegate nint SubclassProc(nint hwnd, uint message, nint wParam, nint lParam, nuint id, nuint data);

    [LibraryImport("comctl32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowSubclass(nint hwnd, nint procedure, nuint id, nuint data);

    [LibraryImport("comctl32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveWindowSubclass(nint hwnd, nint procedure, nuint id);

    [LibraryImport("comctl32.dll")]
    private static partial nint DefSubclassProc(nint hwnd, uint message, nint wParam, nint lParam);

    /// <summary>Whether the message being handled was sent by another thread.</summary>
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool InSendMessage();

    private record struct POINT(int X, int Y);

    [StructLayout(LayoutKind.Sequential)]
    private struct MINMAXINFO
    {
        public POINT Reserved;
        public POINT MaxSize;
        public POINT MaxPosition;
        public POINT MinTrackSize;
        public POINT MaxTrackSize;
    }
}
