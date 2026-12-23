using System.Runtime.InteropServices;
using BetterClipboard.Core.Input;
using BetterClipboard.Windows.Diagnostics;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>Sends keys to the window in front.</summary>
public static class KeyboardInput
{
    public const ushort MaskKey = 0xE8;

    /// <summary>Its own hooks ignore only these: a Win+V sent by PowerToys or AutoHotkey still opens the panel.</summary>
    public const nint OwnInjectionMarker = 0x0B0C_C11B;

    public const nint ReplayMarker = 0x0B0C_C11C;

    private const ushort VK_ESCAPE = 0x1B;

    private static readonly (uint Key, HotkeyModifiers Modifier, bool IsExtended)[] ModifierKeys =
    [
        (VK_LSHIFT, HotkeyModifiers.Shift, false), (VK_RSHIFT, HotkeyModifiers.Shift, false),
        (VK_LCONTROL, HotkeyModifiers.Control, false), (VK_RCONTROL, HotkeyModifiers.Control, true),
        (VK_LMENU, HotkeyModifiers.Alt, false), (VK_RMENU, HotkeyModifiers.Alt, true),
        (VK_LWIN, HotkeyModifiers.Win, true), (VK_RWIN, HotkeyModifiers.Win, true),
    ];

    public static HotkeyModifiers GetHeldModifiers()
    {
        var held = HotkeyModifiers.None;
        foreach (var (key, modifier, _) in ModifierKeys)
        {
            held |= IsDown(key) ? modifier : HotkeyModifiers.None;
        }

        return held;
    }

    public static void MaskWinAndAlt()
    {
        if (NeedsMask(GetHeldModifiers()))
        {
            TapMaskKey();
        }
    }

    public static void TapMaskKey() => Send(MaskTap);

    /// <summary>Lets go of the modifiers that are down: with Shift still held, a paste would arrive as Ctrl+Shift+V.</summary>
    public static void ReleaseModifiers()
    {
        var releases = Releases(IsDown);
        if (releases.Length > 0)
        {
            Send(releases);
        }
    }

    internal static INPUT[] Releases(Func<uint, bool> isDown)
    {
        var held = ModifierKeys.Where(key => isDown(key.Key)).ToArray();
        var modifiers = held.Aggregate(HotkeyModifiers.None, (all, key) => all | key.Modifier);
        return [.. NeedsMask(modifiers) ? MaskTap : [], .. held.Select(key => Key(key.Key, up: true, key.IsExtended))];
    }

    /// <summary>Leaves the modifier down, see <see cref="InputThreadWatch"/>.</summary>
    internal static bool Press(PasteKeys keys) => Send(PressOf(keys)) == 3;

    internal static bool Release(PasteKeys keys) => Send([Key(keys.Modifier, up: true)]) == 1;

    internal static INPUT[] PressOf(PasteKeys keys) =>
        [Key(keys.Modifier, up: false), Key(keys.Key, up: false, keys.IsExtended), Key(keys.Key, up: true, keys.IsExtended)];

    /// <summary>In an app, Esc would cancel something, so check first what is in front.</summary>
    public static bool SendEscape() => Send([Key(VK_ESCAPE, up: false), Key(VK_ESCAPE, up: true)]) == 2;

    public static int TypeAgain(IReadOnlyList<HeldKey> keys) => keys.Count == 0 ? 0 : (int)Send(ReplayEvents(keys));

    internal static INPUT[] ReplayEvents(IReadOnlyList<HeldKey> keys) => [.. keys.Select(key =>
    {
        // A character typed by a program has no key, only its code in place of the scan code.
        bool isCharacter = key.VirtualKey == VK_PACKET;
        return Input(new KEYBDINPUT
        {
            wVk = isCharacter ? (ushort)0 : (ushort)key.VirtualKey,
            wScan = (ushort)key.ScanCode,
            dwFlags = (key.IsUp ? KEYEVENTF_KEYUP : 0) | (key.IsExtended ? KEYEVENTF_EXTENDEDKEY : 0) | (isCharacter ? KEYEVENTF_UNICODE : 0),
            dwExtraInfo = ReplayMarker,
        });
    })];

    public static void SendNoOpMouseInput() =>
        Send([new INPUT { type = INPUT_MOUSE, u = new InputUnion { mi = new MOUSEINPUT { dwExtraInfo = OwnInjectionMarker } } }]);

    internal static bool IsOwn(in KBDLLHOOKSTRUCT key) => (key.flags & LLKHF_INJECTED) != 0 && (nint)key.dwExtraInfo == OwnInjectionMarker;

    private static INPUT[] MaskTap => [Key(MaskKey, up: false), Key(MaskKey, up: true)];

    private static bool NeedsMask(HotkeyModifiers held) => (held & (HotkeyModifiers.Win | HotkeyModifiers.Alt)) != 0;

    private static bool IsDown(uint key) => !Headless.IsOn && (GetAsyncKeyState((int)key) & 0x8000) != 0;

    private static INPUT Key(uint key, bool up, bool isExtended = false) => Input(new KEYBDINPUT
    {
        wVk = (ushort)key,
        dwFlags = (up ? KEYEVENTF_KEYUP : 0) | (isExtended ? KEYEVENTF_EXTENDEDKEY : 0),
        dwExtraInfo = OwnInjectionMarker,
    });

    private static INPUT Input(KEYBDINPUT key) => new() { type = INPUT_KEYBOARD, u = new InputUnion { ki = key } };

    private static uint Send(INPUT[] inputs)
    {
        if (Headless.IsOn)
        {
            Headless.KeysSent += inputs.Length;
            return (uint)inputs.Length;
        }

        return SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }
}
