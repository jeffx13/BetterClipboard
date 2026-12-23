using System.ComponentModel;
using System.Runtime.InteropServices;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Input;
using BetterClipboard.Windows.Diagnostics;
using BetterClipboard.Windows.Interop;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

public readonly record struct PanelKey(uint VirtualKey, HotkeyModifiers Modifiers, bool IsRepeat, string? Text, long Sequence);

public enum FocuslessLeave
{
    ClickedOutside,

    ForegroundChanged,

    DesktopSwitched,

    /// <summary>The panel has not taken its keys for a while, so the hook lets them through instead of losing them.</summary>
    Unresponsive,
}

/// <summary>
/// Gives the panel its keys while another program keeps the keyboard, because some boxes close as soon as their window loses it:
/// renaming in Explorer, a note's name in Obsidian. A hook takes the keys the panel acts on, both down and up, and asks the other
/// program's keyboard layout what they type. Two more notice a click elsewhere and another window coming to the front.
/// </summary>
public sealed class FocuslessPanelInput : IDisposable
{
    /// <summary>Longer than any list takes to load, short enough that a panel that hangs does not keep the keyboard.</summary>
    public static readonly TimeSpan UnresponsiveAfter = TimeSpan.FromSeconds(2);

    /// <summary>Longer than a paste with its keys held down.</summary>
    private static readonly TimeSpan KeyUpWait = TimeSpan.FromSeconds(2);

    /// <summary>Everything runs on this one, so nothing needs a lock.</summary>
    private readonly MessageWindowThread thread;

    /// <summary>Kept: Windows calls it, and a collected one would end the process.</summary>
    private readonly HookProc keyboardProcedure;

    private readonly HookProc mouseProcedure;

    private readonly WinEventProc winEventProcedure;

    private readonly nint winEventPointer;

    /// <summary>Called on the hook's thread, so it may only pass the key on.</summary>
    private readonly Action<PanelKey> onKey;

    /// <summary>Called on the hook's thread, so it may only pass it on. The window is 0 when there is none.</summary>
    private readonly Action<FocuslessLeave, nint> onLeave;

    /// <summary>Called on the hook's thread when another set of modifiers is held, so it may only pass it on.</summary>
    private readonly Action<HotkeyModifiers> onHeld;

    private readonly HashSet<uint> down = [];

    private readonly HashSet<uint> taken = [];

    private nint keyboardHook;

    private nint mouseHook;

    private nint foregroundHook;

    private nint desktopHook;

    /// <summary>
    /// Keeps an instance alive that its owner has lost: otherwise a garbage collection takes what Windows still calls, and the next
    /// key ends the process.
    /// </summary>
    private GCHandle keptWhileHooked;

    private nint panel;

    private nint target;

    private bool taking;

    /// <summary>The safe answer until the panel says otherwise: Ctrl+A is taken.</summary>
    private bool searchIsEmpty;

    private IReadOnlyList<HotkeyGesture> openers = [];

    private bool leftShift, rightShift, leftCtrl, rightCtrl, leftAlt, rightAlt, leftWin, rightWin;

    private HotkeyModifiers toldHeld;

    private bool capsLock;

    private long sequence;

    private long acknowledged;

    private long seenAcknowledged;

    private long waitingSince;

    public FocuslessPanelInput(Action<PanelKey> onKey, Action<FocuslessLeave, nint> onLeave, Action<HotkeyModifiers> onHeld)
    {
        this.onKey = onKey;
        this.onLeave = onLeave;
        this.onHeld = onHeld;
        keyboardProcedure = KeyboardCallback;
        mouseProcedure = MouseCallback;
        winEventProcedure = OnWinEvent;
        winEventPointer = Marshal.GetFunctionPointerForDelegate(winEventProcedure);
        thread = new MessageWindowThread("FocuslessPanelInput", messageOnly: true, priority: ThreadPriority.Highest);
    }

    /// <summary>
    /// The only way to get one. Creating it lets other work of the same thread run, and that may ask for one, too: both must get
    /// the same, or the other's hooks stay installed.
    /// </summary>
    public static FocuslessPanelInput Shared(
        ref FocuslessPanelInput? field, Action<PanelKey> onKey, Action<FocuslessLeave, nint> onLeave, Action<HotkeyModifiers> onHeld) =>
        Shared(ref field, () => new FocuslessPanelInput(onKey, onLeave, onHeld));

    internal static FocuslessPanelInput Shared(ref FocuslessPanelInput? field, Func<FocuslessPanelInput> create) =>
        CreateOnce.Get(ref field, create, extra => _ = Task.Run(extra.Dispose));

    public bool IsEngaged => Volatile.Read(ref keyboardHook) != 0;

    public bool IsTaking => Volatile.Read(ref taking);

    /// <summary>
    /// Only believed while no key is on its way to the panel: it could be the letter that fills the search, and then Ctrl+A must
    /// not reach the other program.
    /// </summary>
    public bool SearchIsEmpty
    {
        get => Volatile.Read(ref searchIsEmpty);
        set => Volatile.Write(ref searchIsEmpty, value);
    }

    /// <summary>The shortcuts that open the panel. They pass, so that a second press closes it.</summary>
    public IReadOnlyList<HotkeyGesture> Openers
    {
        get => Volatile.Read(ref openers);
        set => Volatile.Write(ref openers, value);
    }

    /// <summary>Never throws.</summary>
    public async Task<bool> EngageAsync(nint panelWindow, nint targetWindow)
    {
        if (Headless.IsOn)
        {
            Volatile.Write(ref taking, true);
            return true;
        }

        try
        {
            return await thread.InvokeAsync(() => Engage(panelWindow, targetWindow)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Win32Exception or ObjectDisposedException or InvalidOperationException)
        {
            AppLog.Warn($"The panel could not take the keys without the focus ({ex.Message}); it takes the keyboard instead.");
            return false;
        }
    }

    public void StopTaking() => Volatile.Write(ref taking, false);

    /// <summary>Never throws.</summary>
    public async Task DisengageAsync()
    {
        Volatile.Write(ref taking, false);
        try
        {
            long deadline = Environment.TickCount64 + (long)KeyUpWait.TotalMilliseconds;
            while (Environment.TickCount64 < deadline
                && !Volatile.Read(ref taking)
                && await thread.InvokeAsync(() => keyboardHook != 0 && taken.Count > 0).ConfigureAwait(false))
            {
                await Task.Delay(15).ConfigureAwait(false);
            }

            await thread.InvokeAsync(() => Disengage(force: false)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            AppLog.Warn($"Removing the panel's key hooks failed ({ex.Message}).");
        }
    }

    public void Acknowledge(long keySequence)
    {
        long current = Volatile.Read(ref acknowledged);
        while (keySequence > current)
        {
            long previous = Interlocked.CompareExchange(ref acknowledged, keySequence, current);
            if (previous == current)
            {
                return;
            }

            current = previous;
        }
    }

    public void Dispose()
    {
        Volatile.Write(ref taking, false);
        try
        {
            thread.InvokeAsync(() => Disengage(force: true)).Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException ex)
        {
            AppLog.Warn($"Removing the panel's key hooks failed: {ex.InnerException?.Message}");
        }

        thread.Dispose();
    }

    private static nint RootOf(nint window)
    {
        if (window == 0)
        {
            return 0;
        }

        nint root = GetAncestor(window, GA_ROOTOWNER);
        return root == 0 ? window : root;
    }

    private bool Engage(nint panelWindow, nint targetWindow)
    {
        panel = panelWindow;
        target = RootOf(targetWindow);
        if (keyboardHook == 0)
        {
            // Hooks still waiting for keys to go up keep what they know: those must still be taken.
            down.Clear();
            taken.Clear();
        }

        // The modifiers as they are now (Win may still be down from Win+V), and Caps Lock's toggle, read once and then followed.
        leftShift = IsDown(VK_LSHIFT);
        rightShift = IsDown(VK_RSHIFT);
        leftCtrl = IsDown(VK_LCONTROL);
        rightCtrl = IsDown(VK_RCONTROL);
        leftAlt = IsDown(VK_LMENU);
        rightAlt = IsDown(VK_RMENU);
        leftWin = IsDown(VK_LWIN);
        rightWin = IsDown(VK_RWIN);
        capsLock = (GetKeyState((int)VK_CAPITAL) & 1) != 0;
        RestartAcknowledgmentClock();

        if (keyboardHook == 0)
        {
            nint module = GetModuleHandle(null);
            keyboardHook = SetWindowsHookEx(WH_KEYBOARD_LL, Marshal.GetFunctionPointerForDelegate(keyboardProcedure), module, 0);
            if (keyboardHook == 0)
            {
                AppLog.Warn($"The panel's keyboard hook could not be installed (error {Marshal.GetLastPInvokeError()}); it takes the keyboard instead.");
                return false;
            }

            // From the first installed hook on, this object must outlive the hooks whatever its owner does (see the field).
            if (!keptWhileHooked.IsAllocated)
            {
                keptWhileHooked = GCHandle.Alloc(this);
            }

            // Without it a click elsewhere leaves the panel open and taking keys; Esc, the shortcut and another window coming to
            // the front still close it.
            mouseHook = SetWindowsHookEx(WH_MOUSE_LL, Marshal.GetFunctionPointerForDelegate(mouseProcedure), module, 0);
            if (mouseHook == 0)
            {
                AppLog.Warn($"The panel's mouse hook could not be installed (error {Marshal.GetLastPInvokeError()}); a click outside it may not close it.");
            }

            // Without this app's own windows: menus never come to the front, and Settings does so by a click the other hook sees.
            foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, winEventPointer, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
            desktopHook = SetWinEventHook(EVENT_SYSTEM_DESKTOPSWITCH, EVENT_SYSTEM_DESKTOPSWITCH, 0, winEventPointer, 0, 0, WINEVENT_OUTOFCONTEXT);
        }

        Volatile.Write(ref taking, true);
        toldHeld = HotkeyModifiers.None;
        TellHeld();
        return true;

        static bool IsDown(uint virtualKey) => (GetAsyncKeyState((int)virtualKey) & 0x8000) != 0;
    }

    private void Disengage(bool force)
    {
        if (!force && Volatile.Read(ref taking))
        {
            return;
        }

        Volatile.Write(ref taking, false);
        if (keyboardHook != 0)
        {
            // Cleared first: a callback queued before the removal finds no hook and lets its event pass.
            nint installed = keyboardHook;
            Volatile.Write(ref keyboardHook, 0);
            UnhookWindowsHookEx(installed);
        }

        if (mouseHook != 0)
        {
            nint installed = mouseHook;
            mouseHook = 0;
            UnhookWindowsHookEx(installed);
        }

        if (foregroundHook != 0)
        {
            nint installed = foregroundHook;
            foregroundHook = 0;
            UnhookWinEvent(installed);
        }

        if (desktopHook != 0)
        {
            nint installed = desktopHook;
            desktopHook = 0;
            UnhookWinEvent(installed);
        }

        // Every hook is out: no callback can come any more, so the object may go with its owner (or without one).
        if (keptWhileHooked.IsAllocated)
        {
            keptWhileHooked.Free();
        }

        down.Clear();
        taken.Clear();
    }

    private void RestartAcknowledgmentClock()
    {
        seenAcknowledged = Volatile.Read(ref acknowledged);
        sequence = seenAcknowledged;
        waitingSince = Environment.TickCount64;
    }

    private bool PanelUnresponsive()
    {
        long now = Environment.TickCount64;
        long seen = Volatile.Read(ref acknowledged);
        if (seen != seenAcknowledged)
        {
            seenAcknowledged = seen;
            waitingSince = now;
        }

        return seen < sequence && now - waitingSince > (long)UnresponsiveAfter.TotalMilliseconds;
    }

    private HotkeyModifiers Held()
    {
        var held = HotkeyModifiers.None;
        if (leftShift || rightShift)
        {
            held |= HotkeyModifiers.Shift;
        }

        if (leftCtrl || rightCtrl)
        {
            held |= HotkeyModifiers.Control;
        }

        if (leftAlt || rightAlt)
        {
            held |= HotkeyModifiers.Alt;
        }

        if (leftWin || rightWin)
        {
            held |= HotkeyModifiers.Win;
        }

        return held;
    }

    private void TellHeld()
    {
        var held = Held();
        if (held != toldHeld && Volatile.Read(ref taking))
        {
            toldHeld = held;
            onHeld(held);
        }
    }

    private void Follow(uint virtualKey, bool isUp, bool isRepeat)
    {
        bool isDown = !isUp;
        switch (virtualKey)
        {
            case VK_LSHIFT: leftShift = isDown; break;
            case VK_RSHIFT: rightShift = isDown; break;
            case VK_LCONTROL: leftCtrl = isDown; break;
            case VK_RCONTROL: rightCtrl = isDown; break;
            case VK_LMENU: leftAlt = isDown; break;
            case VK_RMENU: rightAlt = isDown; break;
            case VK_LWIN: leftWin = isDown; break;
            case VK_RWIN: rightWin = isDown; break;
            case VK_CAPITAL when isDown && !isRepeat:
                // Windows toggles Caps Lock on each new press; a held key repeats without toggling.
                capsLock = !capsLock;
                break;
        }
    }

    /// <summary>
    /// With the layout of the program that has the keyboard, asked at every key because the user may switch it. On this thread, so
    /// that an accent waits here for its letter and not in the other program.
    /// </summary>
    private unsafe string? Translate(uint virtualKey, uint scanCode, HotkeyModifiers held)
    {
        nint layout = KeyboardLayouts.Typing();

        byte* state = stackalloc byte[256];
        new Span<byte>(state, 256).Clear();
        if ((held & HotkeyModifiers.Shift) != 0)
        {
            state[VK_SHIFT] = 0x80;
            state[leftShift ? VK_LSHIFT : VK_RSHIFT] = 0x80;
        }

        if ((held & HotkeyModifiers.Control) != 0)
        {
            state[VK_CONTROL] = 0x80;
            state[leftCtrl ? VK_LCONTROL : VK_RCONTROL] = 0x80;
        }

        if ((held & HotkeyModifiers.Alt) != 0)
        {
            state[VK_MENU] = 0x80;
            state[rightAlt ? VK_RMENU : VK_LMENU] = 0x80;
        }

        if (capsLock)
        {
            state[VK_CAPITAL] = 0x01;
        }

        char* buffer = stackalloc char[8];
        int count = ToUnicodeEx(virtualKey, scanCode, state, buffer, 8, 0, layout);
        return count <= 0 ? null : FocuslessKeyRules.Printable(new ReadOnlySpan<char>(buffer, count));
    }

    private unsafe nint KeyboardCallback(int nCode, nint wParam, nint lParam)
    {
        try
        {
            // A callback that arrives after the hook's removal (queued before it) lets the key pass.
            if (nCode >= 0 && keyboardHook != 0)
            {
                var data = (KBDLLHOOKSTRUCT*)lParam;
                uint message = (uint)wParam;
                bool isUp = message is WM_KEYUP or WM_SYSKEYUP;
                uint virtualKey = data->vkCode;
                if (!KeyboardInput.IsOwn(*data) && TakeKey(virtualKey, data->scanCode, isUp))
                {
                    return 1;
                }
            }
        }
        catch (Exception ex)
        {
            // Never let an exception unwind into user32's hook dispatcher.
            AppLog.Error("The panel's keyboard hook failed.", ex);
        }

        return CallNextHookEx(0, nCode, wParam, lParam);
    }

    private bool TakeKey(uint virtualKey, uint scanCode, bool isUp)
    {
        if (isUp)
        {
            down.Remove(virtualKey);
            Follow(virtualKey, isUp: true, isRepeat: false);
            TellHeld();

            // The key-up of a taken key-down is taken too, also after taking stopped: the app saw no key-down for it.
            return taken.Remove(virtualKey);
        }

        bool isRepeat = !down.Add(virtualKey);
        Follow(virtualKey, isUp: false, isRepeat);
        TellHeld();
        if (!Volatile.Read(ref taking))
        {
            return false;
        }

        var held = Held();

        // The key's number first: the panel sets the flag before it confirms the key.
        bool caughtUp = Volatile.Read(ref acknowledged) >= sequence;
        if (!FocuslessKeyRules.Takes(virtualKey, held, searchIsEmpty: caughtUp && Volatile.Read(ref searchIsEmpty))
            || Openers.Contains(new HotkeyGesture(held, virtualKey)))
        {
            return false;
        }

        if (PanelUnresponsive())
        {
            // The panel has not taken a key for seconds: the keyboard goes back to the app rather than to a panel that hangs.
            Volatile.Write(ref taking, false);
            AppLog.Warn($"The panel took no keys for {UnresponsiveAfter.TotalSeconds:0} s; the keyboard went back to the app.");
            onLeave(FocuslessLeave.Unresponsive, 0);
            return false;
        }

        string? text = virtualKey == FocuslessKeyRules.PacketKey
            ? FocuslessKeyRules.Printable([(char)scanCode])
            : FocuslessKeyRules.MayType(virtualKey, held) ? Translate(virtualKey, scanCode, held) : null;

        // The other program saw Alt or Shift go down and will see it go up. Without a key between them, Alt opens its menu bar and
        // Shift switches a Chinese input method between Chinese and English. Once for each press.
        if ((held & (HotkeyModifiers.Alt | HotkeyModifiers.Shift)) != 0 && !isRepeat)
        {
            KeyboardInput.TapMaskKey();
        }

        taken.Add(virtualKey);
        if (Volatile.Read(ref acknowledged) >= sequence)
        {
            // Nothing waits: the panel's answer clock starts with this key.
            waitingSince = Environment.TickCount64;
        }

        sequence++;
        onKey(new PanelKey(virtualKey, held, isRepeat, text, sequence));
        return true;
    }

    private unsafe nint MouseCallback(int nCode, nint wParam, nint lParam)
    {
        try
        {
            uint message = (uint)wParam;
            if (nCode >= 0 && mouseHook != 0 && message is WM_LBUTTONDOWN or WM_RBUTTONDOWN or WM_MBUTTONDOWN or WM_XBUTTONDOWN)
            {
                var data = (MSLLHOOKSTRUCT*)lParam;
                nint under = RootOf(WindowFromPoint(data->pt));
                if (under != panel)
                {
                    onLeave(FocuslessLeave.ClickedOutside, under);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("The panel's mouse hook failed.", ex);
        }

        return CallNextHookEx(0, nCode, wParam, lParam);
    }

    private void OnWinEvent(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint eventThread, uint eventTime)
    {
        try
        {
            if (hook == 0)
            {
                return;
            }

            if (hook == desktopHook && eventType == EVENT_SYSTEM_DESKTOPSWITCH)
            {
                onLeave(FocuslessLeave.DesktopSwitched, 0);
                return;
            }

            if (hook == foregroundHook && eventType == EVENT_SYSTEM_FOREGROUND && hwnd != 0 && idObject == OBJID_WINDOW)
            {
                nint root = RootOf(hwnd);
                if (root != target && root != panel)
                {
                    onLeave(FocuslessLeave.ForegroundChanged, root);
                }
            }
        }
        catch (Exception ex)
        {
            AppLog.Error("The panel's window event hook failed.", ex);
        }
    }
}
