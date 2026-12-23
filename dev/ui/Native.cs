using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;

namespace BetterClipboard.App.Dev;

internal sealed record Picture(int Left, int Top, int Width, int Height, byte[] Bgra);

internal static class Native
{
    private const int WH_CALLWNDPROC = 4, WH_CBT = 5, HCBT_ACTIVATE = 5;
    private const uint WM_SETFOCUS = 0x07, WM_SHOWWINDOW = 0x18, WM_WINDOWPOSCHANGING = 0x46, WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSCOMMAND = 0x112;
    private const uint SWP_NOSIZE = 0x01, SWP_NOMOVE = 0x02, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40;
    private const nint SC_CLOSE = 0xF060;
    private const uint DWMWA_EXTENDED_FRAME_BOUNDS = 9, DWMWA_CLOAK = 13, DWMWA_CLOAKED = 14;

    private static readonly HookProc MessageHook = OnMessage;
    private static readonly HookProc ActivationHook = OnActivation;

    private delegate nint HookProc(int code, nint wParam, nint lParam);

    /// <summary>The window of another program that dev/unseen.cs puts on its desktop.</summary>
    public static nint OtherWindow { get; } = FindWindow("STATIC", "Another program");

    /// <summary>Puts a window above all others, or back among them.</summary>
    public static void SetFloating(nint window, bool floats) => SetWindowPos(window, floats ? -1 : -2, 0, 0, 0, 0, SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE);

    /// <summary>From now on every window of this thread is cloaked before it shows, and none is activated.</summary>
    public static void HideThisThreadsWindows()
    {
        if (OtherWindow == 0)
        {
            throw new InvalidOperationException("Start it with dev/ui.ps1: on the user's own desktop its windows would get buttons in the taskbar.");
        }

        uint thread = GetCurrentThreadId();
        if (SetWindowsHookEx(WH_CALLWNDPROC, MessageHook, 0, thread) == 0 || SetWindowsHookEx(WH_CBT, ActivationHook, 0, thread) == 0)
        {
            throw new InvalidOperationException("The window hooks could not be installed; nothing may show without them.");
        }
    }

    /// <summary>Alt+F4 from the window's own thread; from another one, the close another program asks for.</summary>
    public static void SendClose(nint window) => SendMessage(window, WM_SYSCOMMAND, SC_CLOSE, 0);

    /// <summary>Tells WinUI, and nobody else, that a window has the keyboard: only then does it raise its focus events.</summary>
    public static void PretendFocus(nint window) => EnumChildWindows(
        window,
        (child, _) =>
        {
            SendMessage(child, WM_SETFOCUS, 0, 0);
            return true;
        },
        0);

    /// <summary>A modifier key goes down or up for this thread and a window of it, and for no other program. Posted: a sent one ends the program.</summary>
    public static void SendHeld(nint window, byte key, bool down)
    {
        var state = new byte[256];
        GetKeyboardState(state);
        state[key] = (byte)(down ? 0x80 : 0);
        SetKeyboardState(state);
        EnumChildWindows(
            window,
            (child, _) =>
            {
                PostMessage(child, down ? WM_KEYDOWN : WM_KEYUP, key, down ? 1 : unchecked((nint)0xC0000001));
                return true;
            },
            0);
    }

    /// <summary>This thread's windows that would be on screen, front to back.</summary>
    public static List<nint> ShownWindows()
    {
        var found = new List<nint>();
        EnumThreadWindows(GetCurrentThreadId(), (hwnd, _) =>
        {
            if (IsWindowVisible(hwnd) && GetWindowRect(hwnd, out var r) && r.Right - r.Left > 1 && r.Bottom - r.Top > 1)
            {
                found.Add(hwnd);
            }

            return true;
        }, 0);
        return found;
    }

    public static bool IsCloaked(nint hwnd) => DwmGetWindowAttribute(hwnd, DWMWA_CLOAKED, out int cloaked, sizeof(int)) >= 0 && cloaked != 0;

    public static string ClassOf(nint hwnd)
    {
        var name = new char[128];
        return new string(name, 0, GetClassName(hwnd, name, name.Length));
    }

    public static Rect Frame(nint hwnd) =>
        DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out Rect frame, Marshal.SizeOf<Rect>()) >= 0 ? frame
        : GetWindowRect(hwnd, out var outer) ? outer : default;

    public static Picture? Capture(nint hwnd)
    {
        if (!GetWindowRect(hwnd, out var outer))
        {
            return null;
        }

        int width = outer.Right - outer.Left, height = outer.Bottom - outer.Top;
        nint screen = GetDC(0), dc = CreateCompatibleDC(screen);
        var header = new BitmapHeader { Size = 40, Width = width, Height = -height, Planes = 1, BitCount = 32 };
        nint bitmap = CreateDIBSection(dc, ref header, 0, out nint bits, 0, 0);
        nint old = SelectObject(dc, bitmap);
        try
        {
            if (!PrintWindow(hwnd, dc, 2))
            {
                return null;
            }

            GdiFlush();
            var pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            return new Picture(outer.Left, outer.Top, width, height, pixels);
        }
        finally
        {
            SelectObject(dc, old);
            DeleteObject(bitmap);
            DeleteDC(dc);
            _ = ReleaseDC(0, screen);
        }
    }

    public static async Task SavePngAsync(string path, Picture picture)
    {
        using var stream = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)picture.Width, (uint)picture.Height, 96, 96, picture.Bgra);
        await encoder.FlushAsync();
        stream.Seek(0);
        await using var file = File.Create(path);
        await stream.AsStreamForRead().CopyToAsync(file);
    }

    /// <summary>The pixels of a picture saved here before.</summary>
    public static async Task<byte[]> LoadPngAsync(string path)
    {
        using var file = File.OpenRead(path);
        var decoder = await BitmapDecoder.CreateAsync(file.AsRandomAccessStream());
        return (await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, new(), ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)).DetachPixelData();
    }

    private static nint OnMessage(int code, nint wParam, nint lParam)
    {
        if (code >= 0)
        {
            var sent = Marshal.PtrToStructure<SentMessage>(lParam);
            bool shows = sent.Message == WM_SHOWWINDOW ? sent.WParam != 0
                : sent.Message == WM_WINDOWPOSCHANGING && (Marshal.PtrToStructure<WindowPos>(sent.LParam).Flags & SWP_SHOWWINDOW) != 0;
            if (shows && GetAncestor(sent.Hwnd, 2) == sent.Hwnd)
            {
                int cloak = 1;
                _ = DwmSetWindowAttribute(sent.Hwnd, DWMWA_CLOAK, ref cloak, sizeof(int));
            }
        }

        return CallNextHookEx(0, code, wParam, lParam);
    }

    private static nint OnActivation(int code, nint wParam, nint lParam) =>
        code == HCBT_ACTIVATE ? 1 : CallNextHookEx(0, code, wParam, lParam);

    [StructLayout(LayoutKind.Sequential)]
    public struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SentMessage
    {
        public nint LParam, WParam;
        public uint Message;
        public nint Hwnd;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public nint Hwnd, After;
        public int X, Y, Cx, Cy;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapHeader
    {
        public int Size, Width, Height;
        public short Planes, BitCount;
        public int Compression, SizeImage, XPels, YPels, ClrUsed, ClrImportant, Colors;
    }

    private delegate bool WindowProc(nint hwnd, nint lParam);

    [DllImport("user32.dll")] private static extern nint SetWindowsHookEx(int id, HookProc proc, nint module, uint thread);
    [DllImport("user32.dll")] private static extern nint CallNextHookEx(nint hook, int code, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, WindowProc proc, nint lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(nint parent, WindowProc proc, nint lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern nint SendMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool PostMessage(nint hwnd, uint message, nint wParam, nint lParam);
    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(nint hwnd, [Out] char[] name, int length);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint hwnd, nint dc, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern nint FindWindow(string type, string name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapHeader header, uint usage, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(nint hwnd, uint attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, uint attribute, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(nint hwnd, uint attribute, out Rect value, int size);
}
