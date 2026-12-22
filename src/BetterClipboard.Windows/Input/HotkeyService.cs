using System.ComponentModel;
using System.Runtime.InteropServices;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Input;
using BetterClipboard.Windows.Interop;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>
/// The shortcuts that open the panel. Those that another program has registered (Win+V belongs to Explorer) are taken over with a
/// keyboard hook. Nothing is changed on disk, so Windows has its keys back as soon as the app ends.
/// </summary>
public sealed class HotkeyService : IDisposable
{
    /// <summary>Ids from 0xC000 on belong to shared DLLs.</summary>
    private const int FirstId = 0xB00C;

    private const uint WM_HOOKED_KEYS = WM_APP + 0x20;

    private readonly MessageWindowThread window = new("Input", messageOnly: true);
    private readonly SessionWatcher? sessionWatcher;
    private readonly List<int> registeredIds = [];
    private readonly SwallowedKeys swallowed = new();
    private HotkeyGesture[] hooked = [];
    private HookProc? hookProcedure;
    private nint hook;

    public HotkeyService()
    {
        window.MessageHandler = OnMessage;
        try
        {
            // Windows can drop a hook while the PC is locked or asleep, and does not say so.
            sessionWatcher = new SessionWatcher(reason => window.Post(() => ReinstallHook(reason)));
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            AppLog.Warn($"The keyboard hook will not be installed again after an unlock or a resume: {ex.Message}");
        }
    }

    /// <summary>On the input thread, with what was in front when the keys went down.</summary>
    public event EventHandler<ForegroundContext>? Pressed;

    /// <summary>The shortcuts that do nothing, each with the Win32 error that says why.</summary>
    public IReadOnlyDictionary<HotkeyGesture, int> Refused { get; private set; } = new Dictionary<HotkeyGesture, int>();

    public Task ApplyAsync(IReadOnlyList<HotkeyGesture> gestures, bool takeOver) => window.InvokeAsync(() => Apply(gestures, takeOver));

    public void Dispose()
    {
        try
        {
            window.InvokeAsync(Release).Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException ex)
        {
            AppLog.Warn($"Releasing the shortcuts failed: {ex.InnerException?.Message}");
        }

        sessionWatcher?.Dispose();
        window.Dispose();
    }

    private void Apply(IReadOnlyList<HotkeyGesture> gestures, bool takeOver)
    {
        Release();
        var refused = new Dictionary<HotkeyGesture, int>();
        foreach (var gesture in gestures)
        {
            int id = FirstId + registeredIds.Count;
            if (RegisterHotKey(window.Handle, id, (uint)gesture.Modifiers | MOD_NOREPEAT, gesture.VirtualKey))
            {
                registeredIds.Add(id);
            }
            else
            {
                refused[gesture] = Marshal.GetLastPInvokeError();
            }
        }

        HotkeyGesture[] taken = [.. refused.Where(entry => entry.Value == ERROR_HOTKEY_ALREADY_REGISTERED).Select(entry => entry.Key)];
        if (takeOver && taken.Length > 0 && InstallHook())
        {
            hooked = taken;
            Array.ForEach(taken, gesture => refused.Remove(gesture));
        }

        Refused = refused;
        AppLog.Info($"Shortcuts: {string.Join(", ", gestures)}. Hooked: {string.Join(", ", hooked)}. Refused: {string.Join(", ", refused)}.");
    }

    private void Release()
    {
        registeredIds.ForEach(id => UnregisterHotKey(window.Handle, id));
        registeredIds.Clear();
        RemoveHook();
        hooked = [];
        swallowed.Clear();
    }

    private bool InstallHook()
    {
        HookProc procedure = OnKey;
        nint installed = SetWindowsHookEx(WH_KEYBOARD_LL, Marshal.GetFunctionPointerForDelegate(procedure), GetModuleHandle(null), 0);
        if (installed == 0)
        {
            AppLog.Error($"The keyboard hook could not be installed (error {Marshal.GetLastPInvokeError()}).");
            return false;
        }

        RemoveHook();
        (hookProcedure, hook) = (procedure, installed);
        return true;
    }

    private void RemoveHook()
    {
        if (hook != 0)
        {
            UnhookWindowsHookEx(hook);
            hook = 0;
        }

        // Until here, Windows may still call it.
        GC.KeepAlive(hookProcedure);
        hookProcedure = null;
    }

    private void ReinstallHook(string reason)
    {
        if (hook != 0 && InstallHook())
        {
            // The release of a key that was down at the time went to the lock screen.
            swallowed.Clear();
            AppLog.Info($"The keyboard hook was installed again after {reason}.");
        }
    }

    private nint? OnMessage(uint message, nint wParam, nint lParam)
    {
        if (message != WM_HOOKED_KEYS && !(message == WM_HOTKEY && registeredIds.Contains((int)wParam)))
        {
            return null;
        }

        Pressed?.Invoke(this, ForegroundContext.Capture());
        return 0;
    }

    /// <summary>Every key press on the PC waits for this, so it only decides and leaves the work to the message loop.</summary>
    private unsafe nint OnKey(int code, nint message, nint data)
    {
        try
        {
            if (code >= 0 && !KeyboardInput.IsOwn(*(KBDLLHOOKSTRUCT*)data))
            {
                uint key = ((KBDLLHOOKSTRUCT*)data)->vkCode;
                bool isDown = (uint)message is WM_KEYDOWN or WM_SYSKEYDOWN;
                if (swallowed.OnKey(key, isDown, isDown && IsHooked(key), out bool isPress))
                {
                    if (isPress)
                    {
                        KeyboardInput.MaskWinAndAlt();
                        PostMessage(window.Handle, WM_HOOKED_KEYS, 0, 0);
                    }

                    return 1;
                }
            }
        }
        catch (Exception ex)
        {
            // The caller is Windows, which would end the app.
            AppLog.Error("The keyboard hook failed.", ex);
        }

        return CallNextHookEx(0, code, message, data);
    }

    private bool IsHooked(uint key)
    {
        foreach (var gesture in hooked)
        {
            if (gesture.VirtualKey == key && gesture.Modifiers == KeyboardInput.GetHeldModifiers())
            {
                return true;
            }
        }

        return false;
    }
}
