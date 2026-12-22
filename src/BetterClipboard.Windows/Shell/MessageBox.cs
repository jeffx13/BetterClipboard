using System.Runtime.InteropServices;

namespace BetterClipboard.Windows.Shell;

/// <summary>A plain Windows message, for when the app's own windows cannot be shown.</summary>
public static partial class MessageBox
{
    private const uint YesNo = 0x4;
    private const uint WarningIcon = 0x30;
    private const uint InFront = 0x10000;
    private const int Yes = 6;

    public static bool Ask(string text, string title) => MessageBoxW(0, text, title, YesNo | WarningIcon | InFront) == Yes;

    [LibraryImport("user32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(nint owner, string text, string title, uint type);
}
