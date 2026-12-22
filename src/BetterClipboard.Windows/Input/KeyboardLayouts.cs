using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Search;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>The keyboard layouts the user has installed, and the one they type with.</summary>
public static class KeyboardLayouts
{
    private const int MaxLayouts = 16;

    /// <summary>What a search text would be if it was typed with another installed layout switched on. Empty when that cannot be read.</summary>
    public static IReadOnlyList<string> SearchAlternates(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return [];
        }

        try
        {
            return WrongLayout.Alternates(text, Installed());
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            AppLog.Warn($"Reading the keyboard layouts for the search failed: {ex.Message}");
            return [];
        }
    }

    public static nint Typing() => Typing(GetForegroundWindow(), InputThreadWatch.KeyboardWindow, ThreadOf, GetKeyboardLayout);

    internal static nint Typing(nint foreground, Func<nint, nint> keyboardWindow, Func<nint, uint> threadOf, Func<uint, nint> layoutOf)
    {
        // The focus window can close between the two reads. Thread 0 is the calling one.
        uint thread = foreground == 0 ? 0 : threadOf(keyboardWindow(foreground));
        return layoutOf(thread != 0 || foreground == 0 ? thread : threadOf(foreground));
    }

    internal static unsafe IReadOnlyList<WrongLayout.IKeyboardLayout> Installed()
    {
        var handles = stackalloc nint[MaxLayouts];
        int count = GetKeyboardLayoutList(MaxLayouts, handles);
        var layouts = new List<WrongLayout.IKeyboardLayout>(count);
        for (int i = 0; i < count; i++)
        {
            layouts.Add(new Layout(handles[i]));
        }

        return layouts;
    }

    private static uint ThreadOf(nint window) => window == 0 ? 0 : GetWindowThreadProcessId(window, out _);

    private sealed class Layout(nint handle) : WrongLayout.IKeyboardLayout
    {
        private const int Shift = 0x10;
        private const int Control = 0x11;
        private const int Alt = 0x12;

        private const uint KeepKeyboardState = 4;

        public LayoutKey? KeyOf(char c)
        {
            short scan = VkKeyScanExW((ushort)c, handle);
            return scan == -1 ? null : new LayoutKey(scan & 0xFF, (scan >> 8) & 0xFF);
        }

        /// <returns>Null for a key that types nothing or an accent that waits for its letter.</returns>
        public unsafe string? TextOf(LayoutKey key)
        {
            var state = stackalloc byte[256];
            new Span<byte>(state, 256).Clear();
            state[Shift] = Down(key.Shift & 1);
            state[Control] = Down(key.Shift & 2);
            state[Alt] = Down(key.Shift & 4);
            uint scan = MapVirtualKeyExW((uint)key.VirtualKey, MAPVK_VK_TO_VSC, handle);
            var buffer = stackalloc char[8];
            int written = ToUnicodeEx((uint)key.VirtualKey, scan, state, buffer, 8, KeepKeyboardState, handle);
            return written > 0 ? new string(buffer, 0, written) : null;

            static byte Down(int flag) => flag == 0 ? (byte)0 : (byte)0x80;
        }
    }
}
