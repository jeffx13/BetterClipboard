using System.Runtime.InteropServices;

namespace BetterClipboard.Windows.Interop;

internal static partial class NativeMethods
{
    internal const int WH_MOUSE_LL = 14;
    internal const uint WM_LBUTTONDOWN = 0x0201;
    internal const uint WM_RBUTTONDOWN = 0x0204;
    internal const uint WM_MBUTTONDOWN = 0x0207;
    internal const uint WM_XBUTTONDOWN = 0x020B;
    internal const uint EVENT_SYSTEM_DESKTOPSWITCH = 0x0020;
    internal const uint VK_SHIFT = 0x10;
    internal const uint VK_CONTROL = 0x11;
    internal const uint VK_MENU = 0x12;
    internal const uint VK_CAPITAL = 0x14;
    internal const uint VK_LSHIFT = 0xA0;
    internal const uint VK_RSHIFT = 0xA1;
    internal const uint VK_LCONTROL = 0xA2;
    internal const uint VK_RCONTROL = 0xA3;
    internal const uint VK_LMENU = 0xA4;
    internal const uint VK_RMENU = 0xA5;
    internal const uint VK_LWIN = 0x5B;
    internal const uint VK_RWIN = 0x5C;

    [StructLayout(LayoutKind.Sequential)]
    internal struct MSLLHOOKSTRUCT
    {
        public POINT pt;

        public uint mouseData;

        public uint flags;

        public uint time;

        public nuint dwExtraInfo;
    }

    [LibraryImport("user32.dll")]
    internal static partial nint WindowFromPoint(POINT point);

    /// <summary>
    /// A dead key (a lone accent) answers −1 and is kept in the calling thread's keyboard state, so the next key comes back
    /// combined with it.
    /// </summary>
    [LibraryImport("user32.dll")]
    internal static unsafe partial int ToUnicodeEx(uint wVirtKey, uint wScanCode, byte* lpKeyState, char* pwszBuff, int cchBuff, uint wFlags, nint dwhkl);

    [LibraryImport("user32.dll")]
    internal static partial nint GetKeyboardLayout(uint idThread);

    [LibraryImport("user32.dll")]
    internal static partial short GetKeyState(int nVirtKey);
}
