using System.Runtime.InteropServices;

namespace BetterClipboard.Windows.Interop;

internal static partial class NativeMethods
{
    internal const uint FO_DELETE = 0x0003;

    internal const ushort FOF_SILENT = 0x0004;

    internal const ushort FOF_NOCONFIRMATION = 0x0010;

    internal const ushort FOF_ALLOWUNDO = 0x0040;

    internal const ushort FOF_NOERRORUI = 0x0400;

    [StructLayout(LayoutKind.Sequential)]
    internal struct SHFILEOPSTRUCT
    {
        public nint hwnd;

        public uint wFunc;

        public nint pFrom;

        public nint pTo;

        public ushort fFlags;

        public int fAnyOperationsAborted;

        public nint hNameMappings;

        public nint lpszProgressTitle;
    }

    [LibraryImport("shell32.dll", EntryPoint = "SHFileOperationW")]
    internal static partial int SHFileOperation(ref SHFILEOPSTRUCT fileOp);
}
