using System.Runtime.InteropServices;

namespace BetterClipboard.Windows.Interop;

internal static partial class NativeMethods
{
    internal const uint MAPVK_VK_TO_VSC = 0;

    [LibraryImport("user32.dll")]
    internal static unsafe partial int GetKeyboardLayoutList(int nBuff, nint* lpList);

    [LibraryImport("user32.dll")]
    internal static partial short VkKeyScanExW(ushort ch, nint dwhkl);

    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    internal static partial uint MapVirtualKeyExW(uint uCode, uint uMapType, nint dwhkl);
}
