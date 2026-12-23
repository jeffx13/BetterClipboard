using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>The keys that make a window paste.</summary>
internal readonly record struct PasteKeys(uint Modifier, uint Key, bool IsExtended)
{
    private const uint VK_INSERT = 0x2D;
    private const uint VK_V = 0x56;

    public static readonly PasteKeys CtrlV = new(VK_CONTROL, VK_V, IsExtended: false);

    public static readonly PasteKeys ShiftInsert = new(VK_SHIFT, VK_INSERT, IsExtended: true);

    /// <summary>PuTTY and mintty, the window of Git Bash, hand Ctrl+V to the program that runs in them.</summary>
    public static PasteKeys For(string windowClass) => windowClass is "PuTTY" or "mintty" ? ShiftInsert : CtrlV;
}
