using System.Runtime.InteropServices;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Shell;

/// <summary>The installed fonts whose letters are all equally wide.</summary>
public static class CodeFonts
{
    public static unsafe IReadOnlyList<string> Installed()
    {
        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        var state = GCHandle.Alloc(names);
        nint screen = GetDC(0);
        try
        {
            _ = EnumFontFamiliesExW(screen, new LOGFONTW { lfCharSet = DEFAULT_CHARSET }, &OnFont, GCHandle.ToIntPtr(state), 0);
        }
        finally
        {
            _ = ReleaseDC(0, screen);
            state.Free();
        }

        return [.. names];
    }

    [UnmanagedCallersOnly]
    private static unsafe int OnFont(LOGFONTW* font, TEXTMETRICW* metric, uint type, nint state)
    {
        string name = new(font->lfFaceName);

        // Light, Bold and the like come as families of their own; "@" marks fonts for vertical text.
        if ((metric->tmPitchAndFamily & TMPF_FIXED_PITCH) == 0 && metric->tmWeight == FW_NORMAL && name.Length > 0 && name[0] != '@')
        {
            ((SortedSet<string>)GCHandle.FromIntPtr(state).Target!).Add(name);
        }

        return 1;
    }
}
