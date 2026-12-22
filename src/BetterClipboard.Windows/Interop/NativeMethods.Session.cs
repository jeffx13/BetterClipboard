using System.Runtime.InteropServices;

namespace BetterClipboard.Windows.Interop;

internal static partial class NativeMethods
{
    internal const uint WM_POWERBROADCAST = 0x0218;
    internal const nint PBT_APMRESUMESUSPEND = 0x0007;
    internal const nint PBT_APMRESUMEAUTOMATIC = 0x0012;

    /// <summary>Not zero while the user signs out or the PC shuts down.</summary>
    internal const int SM_SHUTTINGDOWN = 0x2000;
    internal const uint WM_WTSSESSION_CHANGE = 0x02B1;
    internal const nint WTS_SESSION_UNLOCK = 0x8;
    internal const uint NOTIFY_FOR_THIS_SESSION = 0;

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSRegisterSessionNotification(nint hWnd, uint dwFlags);

    [LibraryImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool WTSUnRegisterSessionNotification(nint hWnd);

    [LibraryImport("user32.dll")]
    internal static partial int GetSystemMetrics(int nIndex);
}
