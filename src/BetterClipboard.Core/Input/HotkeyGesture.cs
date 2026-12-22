using System.Globalization;
using BetterClipboard.Core.Localization;

namespace BetterClipboard.Core.Input;

/// <summary>The values are those of RegisterHotKey's MOD_ flags.</summary>
[Flags]
public enum HotkeyModifiers : uint
{
    None = 0,
    Alt = 0x1,
    Control = 0x2,
    Shift = 0x4,
    Win = 0x8,
}

/// <summary>What a key does by itself.</summary>
public enum HotkeyKeyKind
{
    /// <summary>A modifier, a mouse button, or a code that stands for no key press.</summary>
    Unusable,

    Typing,

    /// <summary>Moves the cursor, edits, answers a dialog or switches the input method.</summary>
    Editing,

    /// <summary>Does nothing in a text, so it can be a shortcut without a modifier.</summary>
    Standalone,
}

/// <summary>Keys pressed together. Settings hold them as text: "Ctrl+Alt+Shift+Win+Key", with "0xNN" for a key without a name.</summary>
public readonly record struct HotkeyGesture(HotkeyModifiers Modifiers, uint VirtualKey)
{
    private const uint Tab = 0x09;
    private const uint Escape = 0x1B;
    private const uint Insert = 0x2D;
    private const uint Delete = 0x2E;
    private const uint F1 = 0x70;
    private const uint F4 = 0x73;
    private const uint F24 = 0x87;

    private const HotkeyModifiers Ctrl = HotkeyModifiers.Control;
    private const HotkeyModifiers Alt = HotkeyModifiers.Alt;
    private const HotkeyModifiers Shift = HotkeyModifiers.Shift;
    private const HotkeyModifiers Win = HotkeyModifiers.Win;

    // Punctuation has its name on a US keyboard.
    private static readonly Dictionary<uint, (string? Name, HotkeyKeyKind Kind)> Keys = new()
    {
        [0x01] = ("MouseLeft", HotkeyKeyKind.Unusable), [0x02] = ("MouseRight", HotkeyKeyKind.Unusable),
        [0x04] = ("MouseMiddle", HotkeyKeyKind.Unusable), [0x05] = ("MouseX1", HotkeyKeyKind.Unusable), [0x06] = ("MouseX2", HotkeyKeyKind.Unusable),
        [0x10] = ("Shift", HotkeyKeyKind.Unusable), [0x11] = ("Ctrl", HotkeyKeyKind.Unusable), [0x12] = ("Alt", HotkeyKeyKind.Unusable),
        [0x5B] = ("LeftWin", HotkeyKeyKind.Unusable), [0x5C] = ("RightWin", HotkeyKeyKind.Unusable),
        [0xA0] = ("LeftShift", HotkeyKeyKind.Unusable), [0xA1] = ("RightShift", HotkeyKeyKind.Unusable),
        [0xA2] = ("LeftCtrl", HotkeyKeyKind.Unusable), [0xA3] = ("RightCtrl", HotkeyKeyKind.Unusable),
        [0xA4] = ("LeftAlt", HotkeyKeyKind.Unusable), [0xA5] = ("RightAlt", HotkeyKeyKind.Unusable),

        // From an input method, typed by a program, sent by this app itself (KeyboardInput), and no key at all.
        [0xE5] = (null, HotkeyKeyKind.Unusable), [0xE7] = (null, HotkeyKeyKind.Unusable),
        [0xE8] = (null, HotkeyKeyKind.Unusable), [0xFC] = (null, HotkeyKeyKind.Unusable),

        [0x20] = ("Space", HotkeyKeyKind.Typing),
        [0x60] = ("Num0", HotkeyKeyKind.Typing), [0x61] = ("Num1", HotkeyKeyKind.Typing), [0x62] = ("Num2", HotkeyKeyKind.Typing),
        [0x63] = ("Num3", HotkeyKeyKind.Typing), [0x64] = ("Num4", HotkeyKeyKind.Typing), [0x65] = ("Num5", HotkeyKeyKind.Typing),
        [0x66] = ("Num6", HotkeyKeyKind.Typing), [0x67] = ("Num7", HotkeyKeyKind.Typing), [0x68] = ("Num8", HotkeyKeyKind.Typing),
        [0x69] = ("Num9", HotkeyKeyKind.Typing), [0x6A] = ("NumMultiply", HotkeyKeyKind.Typing), [0x6B] = ("NumPlus", HotkeyKeyKind.Typing),
        [0x6C] = ("NumSeparator", HotkeyKeyKind.Typing), [0x6D] = ("NumMinus", HotkeyKeyKind.Typing), [0x6E] = ("NumDecimal", HotkeyKeyKind.Typing),
        [0x6F] = ("NumDivide", HotkeyKeyKind.Typing),
        [0xBA] = (";", HotkeyKeyKind.Typing), [0xBB] = ("=", HotkeyKeyKind.Typing), [0xBC] = (",", HotkeyKeyKind.Typing),
        [0xBD] = ("-", HotkeyKeyKind.Typing), [0xBE] = (".", HotkeyKeyKind.Typing), [0xBF] = ("/", HotkeyKeyKind.Typing),
        [0xC0] = ("`", HotkeyKeyKind.Typing), [0xC1] = ("AbntC1", HotkeyKeyKind.Typing), [0xC2] = ("AbntC2", HotkeyKeyKind.Typing),
        [0xDB] = ("[", HotkeyKeyKind.Typing), [0xDC] = ("\\", HotkeyKeyKind.Typing), [0xDD] = ("]", HotkeyKeyKind.Typing),
        [0xDE] = ("'", HotkeyKeyKind.Typing), [0xDF] = ("Oem8", HotkeyKeyKind.Typing), [0xE2] = ("Oem102", HotkeyKeyKind.Typing),

        [0x08] = ("Backspace", HotkeyKeyKind.Editing), [Tab] = ("Tab", HotkeyKeyKind.Editing), [0x0C] = ("Clear", HotkeyKeyKind.Editing),
        [0x0D] = ("Enter", HotkeyKeyKind.Editing), [Escape] = ("Esc", HotkeyKeyKind.Editing),
        [0x21] = ("PageUp", HotkeyKeyKind.Editing), [0x22] = ("PageDown", HotkeyKeyKind.Editing),
        [0x23] = ("End", HotkeyKeyKind.Editing), [0x24] = ("Home", HotkeyKeyKind.Editing),
        [0x25] = ("Left", HotkeyKeyKind.Editing), [0x26] = ("Up", HotkeyKeyKind.Editing),
        [0x27] = ("Right", HotkeyKeyKind.Editing), [0x28] = ("Down", HotkeyKeyKind.Editing),
        [Insert] = ("Insert", HotkeyKeyKind.Editing), [Delete] = ("Delete", HotkeyKeyKind.Editing),
        [0x15] = ("Kana", HotkeyKeyKind.Editing), [0x16] = ("ImeOn", HotkeyKeyKind.Editing), [0x17] = ("Junja", HotkeyKeyKind.Editing),
        [0x18] = ("Final", HotkeyKeyKind.Editing), [0x19] = ("Kanji", HotkeyKeyKind.Editing), [0x1A] = ("ImeOff", HotkeyKeyKind.Editing),
        [0x1C] = ("Convert", HotkeyKeyKind.Editing), [0x1D] = ("NonConvert", HotkeyKeyKind.Editing), [0x1E] = ("Accept", HotkeyKeyKind.Editing),
        [0x1F] = ("ModeChange", HotkeyKeyKind.Editing),

        [0x03] = ("Break", HotkeyKeyKind.Standalone), [0x13] = ("Pause", HotkeyKeyKind.Standalone), [0x14] = ("CapsLock", HotkeyKeyKind.Standalone),
        [0x29] = ("Select", HotkeyKeyKind.Standalone), [0x2A] = ("Print", HotkeyKeyKind.Standalone), [0x2B] = ("Execute", HotkeyKeyKind.Standalone),
        [0x2C] = ("PrintScreen", HotkeyKeyKind.Standalone), [0x2F] = ("Help", HotkeyKeyKind.Standalone),
        [0x5D] = ("Apps", HotkeyKeyKind.Standalone), [0x5F] = ("Sleep", HotkeyKeyKind.Standalone),
        [0x90] = ("NumLock", HotkeyKeyKind.Standalone), [0x91] = ("ScrollLock", HotkeyKeyKind.Standalone),
        [0xA6] = ("BrowserBack", HotkeyKeyKind.Standalone), [0xA7] = ("BrowserForward", HotkeyKeyKind.Standalone),
        [0xA8] = ("BrowserRefresh", HotkeyKeyKind.Standalone), [0xA9] = ("BrowserStop", HotkeyKeyKind.Standalone),
        [0xAA] = ("BrowserSearch", HotkeyKeyKind.Standalone), [0xAB] = ("BrowserFavorites", HotkeyKeyKind.Standalone),
        [0xAC] = ("BrowserHome", HotkeyKeyKind.Standalone), [0xAD] = ("VolumeMute", HotkeyKeyKind.Standalone),
        [0xAE] = ("VolumeDown", HotkeyKeyKind.Standalone), [0xAF] = ("VolumeUp", HotkeyKeyKind.Standalone),
        [0xB0] = ("MediaNext", HotkeyKeyKind.Standalone), [0xB1] = ("MediaPrevious", HotkeyKeyKind.Standalone),
        [0xB2] = ("MediaStop", HotkeyKeyKind.Standalone), [0xB3] = ("MediaPlayPause", HotkeyKeyKind.Standalone),
        [0xB4] = ("LaunchMail", HotkeyKeyKind.Standalone), [0xB5] = ("LaunchMedia", HotkeyKeyKind.Standalone),
        [0xB6] = ("LaunchApp1", HotkeyKeyKind.Standalone), [0xB7] = ("LaunchApp2", HotkeyKeyKind.Standalone),
        [0xF6] = ("Attn", HotkeyKeyKind.Standalone), [0xF7] = ("CrSel", HotkeyKeyKind.Standalone), [0xF8] = ("ExSel", HotkeyKeyKind.Standalone),
        [0xF9] = ("EraseEof", HotkeyKeyKind.Standalone), [0xFA] = ("Play", HotkeyKeyKind.Standalone), [0xFB] = ("Zoom", HotkeyKeyKind.Standalone),
        [0xFD] = ("PA1", HotkeyKeyKind.Standalone), [0xFE] = ("OemClear", HotkeyKeyKind.Standalone),
    };

    private static readonly Dictionary<string, uint> KeysByName =
        Keys.Where(key => key.Value.Name is not null).ToDictionary(key => key.Value.Name!, key => key.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>Reads keys that can open the panel from any app.</summary>
    public static bool TryParse(string? text, out HotkeyGesture gesture)
    {
        if (TryParseChord(text, out gesture) && Problem(gesture.Modifiers, gesture.VirtualKey) is null)
        {
            return true;
        }

        gesture = default;
        return false;
    }

    /// <summary>Reads keys of the panel itself, which may be a letter or Ctrl+C.</summary>
    public static bool TryParseChord(string? text, out HotkeyGesture gesture)
    {
        gesture = default;
        var parts = (text ?? string.Empty).Split('+', StringSplitOptions.TrimEntries);
        var modifiers = HotkeyModifiers.None;
        foreach (string part in parts[..^1])
        {
            var modifier = part.ToUpperInvariant() switch
            {
                "CTRL" => Ctrl,
                "ALT" => Alt,
                "SHIFT" => Shift,
                "WIN" => Win,
                _ => HotkeyModifiers.None,
            };
            if (modifier == HotkeyModifiers.None || (modifiers & modifier) != 0)
            {
                return false;
            }

            modifiers |= modifier;
        }

        if (KeyOf(parts[^1]) is not { } key || KindOf(key) == HotkeyKeyKind.Unusable)
        {
            return false;
        }

        gesture = new HotkeyGesture(modifiers, key);
        return true;
    }

    /// <summary>Why keys cannot open the panel, told to the user; null when they can.</summary>
    public static string? Problem(HotkeyModifiers modifiers, uint virtualKey)
    {
        var kind = KindOf(virtualKey);
        if (kind == HotkeyKeyKind.Unusable)
        {
            return UiText.Format($"{KeyName(virtualKey)} cannot be a shortcut. Press another key.");
        }

        string keys = new HotkeyGesture(modifiers, virtualKey).ToString();
        bool isWindowsOwn = virtualKey switch
        {
            Delete => (modifiers & (Ctrl | Alt)) == (Ctrl | Alt),
            'L' => modifiers == Win,
            Tab => (modifiers & (Alt | Win)) == Alt,
            Escape => modifiers is Ctrl or (Ctrl | Shift) || (modifiers & (Ctrl | Alt | Win)) == Alt,
            F4 => modifiers == Alt,
            _ => false,
        };
        if (isWindowsOwn)
        {
            return UiText.Format($"Windows needs {keys} for itself. Press other keys.");
        }

        // What is copied with them is recorded, and the app itself pastes with Ctrl+V.
        if (modifiers == Ctrl && virtualKey is 'C' or 'X' or 'V' or Insert)
        {
            return UiText.Format($"Every app copies or pastes with {keys}. Press other keys.");
        }

        return kind != HotkeyKeyKind.Standalone && (modifiers & ~Shift) == HotkeyModifiers.None
            ? UiText.Format($"{keys} would stop working in every other app. Hold Ctrl, Alt or Win with it.")
            : null;
    }

    public static HotkeyKeyKind KindOf(uint virtualKey) => virtualKey switch
    {
        0 or > 0xFE => HotkeyKeyKind.Unusable,
        >= 'A' and <= 'Z' or >= '0' and <= '9' => HotkeyKeyKind.Typing,

        // Japanese keyboards switch the input method with them.
        >= 0xE9 and <= 0xF5 => HotkeyKeyKind.Editing,
        _ => Keys.TryGetValue(virtualKey, out var key) ? key.Kind : HotkeyKeyKind.Standalone,
    };

    public static bool IsModifierKey(uint virtualKey) => virtualKey is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or (>= 0xA0 and <= 0xA5);

    private static string KeyName(uint virtualKey) => virtualKey switch
    {
        >= 'A' and <= 'Z' or >= '0' and <= '9' => ((char)virtualKey).ToString(),
        >= F1 and <= F24 => string.Create(CultureInfo.InvariantCulture, $"F{virtualKey - F1 + 1}"),
        _ => Keys.TryGetValue(virtualKey, out var key) && key.Name is not null ? key.Name : $"0x{virtualKey:X2}",
    };

    public override string ToString() =>
        ((Modifiers & Ctrl) != 0 ? "Ctrl+" : null)
        + ((Modifiers & Alt) != 0 ? "Alt+" : null)
        + ((Modifiers & Shift) != 0 ? "Shift+" : null)
        + ((Modifiers & Win) != 0 ? "Win+" : null)
        + KeyName(VirtualKey);

    private static uint? KeyOf(string name)
    {
        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0]))
        {
            return char.ToUpperInvariant(name[0]);
        }

        if (name.StartsWith('F') || name.StartsWith('f'))
        {
            if (uint.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out uint number) && number is >= 1 and <= 24)
            {
                return F1 + number - 1;
            }
        }

        if (name.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(name.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint code) && code is > 0 and <= 0xFE)
        {
            return code;
        }

        return KeysByName.TryGetValue(name, out uint key) ? key : null;
    }
}
