using BetterClipboard.Core.Input;
namespace BetterClipboard.Windows.Input;

/// <summary>
/// Which keys the panel takes from the program in front while that keeps the keyboard. One that got through would act on what the
/// user wants to paste into: a letter goes into a file's name, F5 ends the renaming.
/// </summary>
public static class FocuslessKeyRules
{
    private const uint KeyA = 0x41;

    public const uint PacketKey = 0xE7;

    public static bool IsModifier(uint virtualKey) => virtualKey is
        0x10 or 0x11 or 0x12 // VK_SHIFT, VK_CONTROL, VK_MENU
        or (>= 0xA0 and <= 0xA5) // VK_LSHIFT .. VK_RMENU
        or 0x5B or 0x5C; // VK_LWIN, VK_RWIN

    public static bool IsSelectAll(uint virtualKey, HotkeyModifiers held) => virtualKey == KeyA && held == HotkeyModifiers.Control;

    public static bool Takes(uint virtualKey, HotkeyModifiers held, bool searchIsEmpty = false)
    {
        if (IsModifier(virtualKey) || (held & HotkeyModifiers.Win) != 0)
        {
            return false;
        }

        if (searchIsEmpty && IsSelectAll(virtualKey, held))
        {
            return false;
        }

        bool alt = (held & HotkeyModifiers.Alt) != 0;
        bool ctrl = (held & HotkeyModifiers.Control) != 0;
        return virtualKey switch
        {
            // Alt+Tab (and Ctrl+Alt+Tab, its sticky form): the task switcher.
            0x09 when alt => false,

            // Alt+Esc (next window), Ctrl+Esc (Start), Ctrl+Shift+Esc (Task Manager).
            0x1B when alt || ctrl => false,
            _ => !PassesAlways(virtualKey),
        };
    }

    /// <summary>Ctrl alone and Alt alone are shortcuts, never typing.</summary>
    public static bool MayType(uint virtualKey, HotkeyModifiers held)
    {
        bool alt = (held & HotkeyModifiers.Alt) != 0;
        bool ctrl = (held & HotkeyModifiers.Control) != 0;
        return alt == ctrl && (held & HotkeyModifiers.Win) == 0 && !IsModifier(virtualKey) && !PassesAlways(virtualKey);
    }

    /// <returns>Null when none is left.</returns>
    public static string? Printable(ReadOnlySpan<char> typed)
    {
        Span<char> kept = stackalloc char[typed.Length];
        int count = 0;
        foreach (char c in typed)
        {
            if (!char.IsControl(c))
            {
                kept[count++] = c;
            }
        }

        return count == 0 ? null : new string(kept[..count]);
    }

    private static bool PassesAlways(uint virtualKey) => virtualKey switch
    {
        0x14 or 0x90 or 0x91 => true, // Caps Lock, Num Lock, Scroll Lock
        0x2C or 0x5F => true, // Print Screen, Sleep
        >= 0xA6 and <= 0xB7 => true, // browser, volume, media and launch keys
        0x15 or 0x17 or 0x18 or 0x19 or 0x1C or 0x1D or 0x1E or 0x1F => true, // input method modes (Kana/Hangul, Junja, Final, Hanja/Kanji, Convert, NonConvert, Accept, ModeChange)
        0xE5 => true, // VK_PROCESSKEY: a key an input method already took
        >= 0xF0 and <= 0xF6 => true, // the Japanese input method's OEM keys (Eisu, Katakana/Hiragana, Hankaku/Zenkaku, Roman)
        KeyboardInput.MaskKey => true, // tapped so that releasing Win or Alt opens nothing
        _ => false,
    };
}
