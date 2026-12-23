using BetterClipboard.Core.Input;
using BetterClipboard.Core.Settings;
using BetterClipboard.Windows.Input;
using BetterClipboard.Windows.Interop;

namespace BetterClipboard.Windows.Tests;

public sealed class HotkeyTests
{
    private const uint V = 0x56;

    [Fact]
    public void SwallowedKeys_TakeTheWholeKeystroke()
    {
        var keys = new SwallowedKeys();

        Assert.True(keys.OnKey(V, isDown: true, take: true, out bool isPress));
        Assert.True(isPress);
        Assert.True(keys.OnKey(V, isDown: true, take: true, out isPress));
        Assert.False(isPress);
        Assert.True(keys.OnKey(V, isDown: true, take: false, out isPress));
        Assert.True(keys.OnKey(V, isDown: false, take: false, out isPress));
        Assert.False(isPress);
        Assert.False(keys.Any);

        // A press that other programs saw: they must see its release too.
        Assert.False(keys.OnKey(V, isDown: true, take: false, out _));
        Assert.False(keys.OnKey(V, isDown: false, take: false, out _));
    }

    [Fact]
    public void Parse_KeepsEachUsableShortcutOnce()
    {
        Assert.Equal(["Win+V", "Alt+Win+V", "Ctrl+Alt+F9"], HotkeyList.Parse(["Win+V", "alt + win + v", "Win+Alt+V", "Ctrl+NoSuchKey", null, "V", "Ctrl+Alt+F9", "win+v"]).Select(key => key.ToString()));
        Assert.Equal(AppSettings.MaxOpenHotkeys, HotkeyList.Parse(Enumerable.Range(1, 24).Select(i => $"Ctrl+Alt+F{i}")).Count);
    }

    /// <summary>Released as plain Shift, Ctrl or Alt, the right one would stay down and turn the paste into another shortcut.</summary>
    [Fact]
    public void ReleaseModifiers_ReleasesTheSideThatIsDown()
    {
        Assert.Empty(KeyboardInput.Releases(_ => false));
        Assert.Equal([NativeMethods.VK_RSHIFT], Keys(NativeMethods.VK_RSHIFT));
        Assert.Equal([NativeMethods.VK_LCONTROL, NativeMethods.VK_RCONTROL], Keys(NativeMethods.VK_LCONTROL, NativeMethods.VK_RCONTROL));
        Assert.Equal([KeyboardInput.MaskKey, KeyboardInput.MaskKey, NativeMethods.VK_RMENU], Keys(NativeMethods.VK_RMENU));
        Assert.Equal([KeyboardInput.MaskKey, KeyboardInput.MaskKey, NativeMethods.VK_LSHIFT, NativeMethods.VK_LWIN], Keys(NativeMethods.VK_LWIN, NativeMethods.VK_LSHIFT));

        static IEnumerable<uint> Keys(params uint[] held)
        {
            var events = KeyboardInput.Releases(held.Contains);
            Assert.All(events.Where(key => key.u.ki.wVk != KeyboardInput.MaskKey), key => Assert.NotEqual(0u, key.u.ki.dwFlags & NativeMethods.KEYEVENTF_KEYUP));
            return events.Select(key => (uint)key.u.ki.wVk);
        }
    }

    /// <summary>Without the "extended" flag, Shift+Insert would be Shift+0 of the number pad.</summary>
    [Theory]
    [InlineData("PuTTY", 0x10, 0x2D, true)]
    [InlineData("mintty", 0x10, 0x2D, true)]
    [InlineData("Notepad", 0x11, 0x56, false)]
    public void Paste_SendsTheKeysTheWindowPastesAt(string windowClass, int modifier, int key, bool isExtended)
    {
        var events = KeyboardInput.PressOf(PasteKeys.For(windowClass)).Select(input => input.u.ki);
        uint flags = isExtended ? NativeMethods.KEYEVENTF_EXTENDEDKEY : 0;
        Assert.Equal([(modifier, 0u), (key, flags), (key, flags | NativeMethods.KEYEVENTF_KEYUP)], events.Select(input => ((int)input.wVk, input.dwFlags)));
    }

    [Fact]
    public async Task Service_RegistersWhatIsFree_AndNamesWhatIsTaken()
    {
        const int OwnerId = 0x7100;
        const int NeedsADesktop = 1459;
        HotkeyGesture[] keys = [.. HotkeyList.Parse(["Ctrl+Alt+Shift+F21", "Ctrl+Alt+Shift+F22", "Ctrl+Alt+Shift+F23"])];
        var (taken, first, second) = (keys[0], keys[1], keys[2]);
        using var owner = new MessageWindowThread("HotkeyOwner", messageOnly: true);
        int error = await TryRegisterAsync(taken, OwnerId);
        Assert.SkipWhen(error == NeedsADesktop, "This session has no desktop, and with it no shortcuts.");
        Assert.Equal(0, error);
        using var service = new HotkeyService();

        await service.ApplyAsync([first, taken, second], takeOver: false);
        Assert.Equal([KeyValuePair.Create(taken, NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED)], service.Refused);
        Assert.Equal(NativeMethods.ERROR_HOTKEY_ALREADY_REGISTERED, await TryRegisterAsync(second, OwnerId + 1));

        await service.ApplyAsync([second], takeOver: false);
        Assert.Empty(service.Refused);
        Assert.Equal(0, await TryRegisterAsync(first, OwnerId + 1));

        service.Dispose();
        Assert.Equal(0, await TryRegisterAsync(second, OwnerId + 2));

        Task<int> TryRegisterAsync(HotkeyGesture gesture, int id) => owner.InvokeAsync(() =>
            NativeMethods.RegisterHotKey(owner.Handle, id, (uint)gesture.Modifiers | NativeMethods.MOD_NOREPEAT, gesture.VirtualKey) ? 0 : System.Runtime.InteropServices.Marshal.GetLastPInvokeError());
    }
}
