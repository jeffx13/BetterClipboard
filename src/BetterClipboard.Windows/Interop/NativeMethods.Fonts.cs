using System.Runtime.InteropServices;

namespace BetterClipboard.Windows.Interop;

internal static unsafe partial class NativeMethods
{
    internal const byte DEFAULT_CHARSET = 1;
    internal const int FW_NORMAL = 400;

    /// <summary>Set for fonts whose letters differ in width, despite its name.</summary>
    internal const byte TMPF_FIXED_PITCH = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct LOGFONTW
    {
        internal int lfHeight, lfWidth, lfEscapement, lfOrientation, lfWeight;
        internal byte lfItalic, lfUnderline, lfStrikeOut, lfCharSet, lfOutPrecision, lfClipPrecision, lfQuality, lfPitchAndFamily;
        internal fixed char lfFaceName[32];
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct TEXTMETRICW
    {
        internal int tmHeight, tmAscent, tmDescent, tmInternalLeading, tmExternalLeading, tmAveCharWidth, tmMaxCharWidth, tmWeight, tmOverhang, tmDigitizedAspectX, tmDigitizedAspectY;
        internal char tmFirstChar, tmLastChar, tmDefaultChar, tmBreakChar;
        internal byte tmItalic, tmUnderlined, tmStruckOut, tmPitchAndFamily, tmCharSet;
    }

    [LibraryImport("gdi32.dll")]
    internal static partial int EnumFontFamiliesExW(nint hdc, in LOGFONTW filter, delegate* unmanaged<LOGFONTW*, TEXTMETRICW*, uint, nint, int> found, nint state, uint flags);

    [LibraryImport("user32.dll")]
    internal static partial nint GetDC(nint hwnd);

    [LibraryImport("user32.dll")]
    internal static partial int ReleaseDC(nint hwnd, nint hdc);
}
