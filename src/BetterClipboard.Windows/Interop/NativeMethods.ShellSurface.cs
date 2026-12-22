using System.Runtime.InteropServices;

namespace BetterClipboard.Windows.Interop;

internal static partial class NativeMethods
{
    /// <summary>Undocumented, there since Windows 8. Start, Search and the notification center lie in bands above every app window.</summary>
    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static partial bool GetWindowBand(nint hWnd, out uint pdwBand);
}
