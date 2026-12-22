using System.Runtime.InteropServices;

namespace BetterClipboard.Windows.Interop;

internal static partial class NativeMethods
{
    internal const uint OBJID_CARET = 0xFFFFFFF8;
    internal static readonly Guid IID_IAccessible = new(0x618736E0, 0x3C3D, 0x11CF, 0x81, 0x0C, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);
    internal const uint COINIT_MULTITHREADED = 0x0;
    internal const int IUnknownReleaseSlot = 2;
    internal const int IAccessibleAccLocationSlot = 22;
    internal const ushort VT_I4 = 3;

    /// <summary>Of the size of a real VARIANT, because accLocation takes it by value.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct VARIANT_I4
    {
        public ushort vt;

        public ushort wReserved1;

        public ushort wReserved2;

        public ushort wReserved3;

        public nint value;

        public nint record;

        public static VARIANT_I4 ChildSelf => new() { vt = VT_I4 };
    }

    /// <summary>Waits for the window's thread, as does every call of the object it returns.</summary>
    [LibraryImport("oleacc.dll")]
    internal static partial int AccessibleObjectFromWindow(nint hwnd, uint dwId, in Guid riid, out nint ppvObject);

    [LibraryImport("ole32.dll")]
    internal static partial int CoInitializeEx(nint pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    internal static partial void CoUninitialize();
}
