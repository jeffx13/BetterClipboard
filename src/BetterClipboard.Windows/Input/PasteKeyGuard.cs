using System.ComponentModel;
using System.Runtime.InteropServices;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Windows.Interop;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <param name="ScanCode">For VK_PACKET the character itself.</param>
public readonly record struct HeldKey(uint VirtualKey, uint ScanCode, uint Flags)
{
    public bool IsUp => (Flags & LLKHF_UP) != 0;

    public bool IsExtended => (Flags & LLKHF_EXTENDED) != 0;
}

public readonly record struct HeldKeysRelease(int Held, int Typed);

/// <summary>
/// Holds back what the user types while a paste keeps Ctrl down, and types it afterwards in the same order. Otherwise an Enter that
/// should send the pasted text arrives as Ctrl+Enter.
/// </summary>
public sealed class PasteKeyGuard : IDisposable
{
    /// <summary>Longer than any paste, short enough that a lost release does not keep the keyboard.</summary>
    private static readonly TimeSpan MaximumEngagement = TimeSpan.FromSeconds(5);

    /// <summary>More than anybody types in that time; what comes after passes through.</summary>
    private const int MaximumHeldKeys = 512;

    private static readonly Lock SharedLock = new();

    private static PasteKeyGuard? shared;

    /// <summary>Everything runs on this one, so nothing needs a lock.</summary>
    private readonly MessageWindowThread thread;

    /// <summary>Kept: Windows calls it, and a collected one would end the process.</summary>
    private readonly HookProc hookProcedure;

    private readonly TimeSpan maximumEngagement;

    private readonly List<HeldKey> held = [];

    private nint hookHandle;

    private int depth;

    /// <summary>So that the time limit of an earlier paste does not end a later one.</summary>
    private int engagement;

    /// <summary>Ends one that nobody ended.</summary>
    private Timer? watchdog;

    public PasteKeyGuard()
        : this(MaximumEngagement)
    {
    }

    internal PasteKeyGuard(TimeSpan maximumEngagement)
    {
        this.maximumEngagement = maximumEngagement;
        hookProcedure = HookCallback;

        // Above every other thread of the app: Windows drops a low-level hook whose callback answers too late.
        thread = new MessageWindowThread("PasteKeyGuard", messageOnly: true, priority: ThreadPriority.Highest);
    }

    public bool IsEngaged => Volatile.Read(ref hookHandle) != 0;

    /// <returns>Null when it cannot be created; the paste goes on without it.</returns>
    public static PasteKeyGuard? TryGetShared()
    {
        lock (SharedLock)
        {
            if (shared is null)
            {
                try
                {
                    // Creating it lets other work of the UI thread run, and that may be a second paste: the first one stored
                    // counts, and the other is closed on another thread, because closing waits.
                    CreateOnce.Get(ref shared, () => new PasteKeyGuard(), extra => _ = Task.Run(extra.Dispose));
                }
                catch (Win32Exception ex)
                {
                    AppLog.Warn($"The paste's key guard could not start ({ex.Message}); keys typed while a paste holds Ctrl may arrive as Ctrl+key.");
                }
            }

            return shared;
        }
    }

    /// <summary>Never throws: without it, the keys are only not held back.</summary>
    public async Task<bool> EngageAsync()
    {
        try
        {
            return await thread.InvokeAsync(Engage).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is Win32Exception or ObjectDisposedException or InvalidOperationException)
        {
            AppLog.Warn($"The paste's key guard could not engage ({ex.Message}); keys typed while the paste holds Ctrl may arrive as Ctrl+key.");
            return false;
        }
    }

    /// <summary>Never throws.</summary>
    public async Task<HeldKeysRelease> ReleaseAsync()
    {
        try
        {
            return await thread.InvokeAsync(() => Release(watchdogFor: null)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ObjectDisposedException or InvalidOperationException)
        {
            AppLog.Warn($"The paste's key guard could not be released ({ex.Message}).");
            return default;
        }
    }

    public void Dispose()
    {
        try
        {
            thread.InvokeAsync(() =>
            {
                depth = 1;
                return Release(watchdogFor: null);
            }).Wait(TimeSpan.FromSeconds(2));
        }
        catch (AggregateException ex)
        {
            AppLog.Warn($"Removing the paste's key guard failed: {ex.InnerException?.Message}");
        }

        thread.Dispose();
    }

    /// <param name="held">Oldest first; empty afterwards.</param>
    internal static HeldKeysRelease Drain(List<HeldKey> held, Func<IReadOnlyList<HeldKey>, int> typeAgain)
    {
        int heldCount = 0;
        int typed = 0;
        while (held.Count > 0)
        {
            var batch = held.ToArray();
            held.Clear();
            heldCount += batch.Length;
            typed += typeAgain(batch);
        }

        return new HeldKeysRelease(heldCount, typed);
    }

    internal static bool Holds(uint flags, nint extraInfo) =>
        (flags & LLKHF_INJECTED) == 0 || (extraInfo != KeyboardInput.OwnInjectionMarker && extraInfo != KeyboardInput.ReplayMarker);

    private bool Engage()
    {
        if (depth++ > 0)
        {
            return true;
        }

        held.Clear();
        nint handle = SetWindowsHookEx(WH_KEYBOARD_LL, Marshal.GetFunctionPointerForDelegate(hookProcedure), GetModuleHandle(null), 0);
        if (handle == 0)
        {
            depth = 0;
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "The paste's key guard hook could not be installed.");
        }

        Volatile.Write(ref hookHandle, handle);
        int id = ++engagement;

        // Should the caller never release it (a paste that died between its finally's lines), the guard lets go by itself.
        watchdog = new Timer(_ => thread.Post(() => Release(watchdogFor: id)), null, maximumEngagement, Timeout.InfiniteTimeSpan);
        return true;
    }

    /// <param name="watchdogFor">The paste whose time is up; null when its caller ends it.</param>
    private HeldKeysRelease Release(int? watchdogFor)
    {
        if (watchdogFor is { } id)
        {
            if (id != engagement || hookHandle == 0)
            {
                // A watchdog of an engagement that was released already.
                return default;
            }

            AppLog.Warn($"The paste's key guard was not released within {maximumEngagement.TotalMilliseconds:0} ms; it let go by itself.");
            depth = 1;
        }

        if (depth == 0 || --depth > 0)
        {
            return default;
        }

        watchdog?.Dispose();
        watchdog = null;

        // While the hook is still there, so that what is typed meanwhile follows in order.
        var release = Drain(held, KeyboardInput.TypeAgain);
        nint handle = hookHandle;
        Volatile.Write(ref hookHandle, 0);
        if (handle != 0)
        {
            UnhookWindowsHookEx(handle);
        }

        if (release.Typed < release.Held)
        {
            AppLog.Warn($"Of {release.Held} key events typed while a paste held Ctrl down, {release.Held - release.Typed} could not be typed again (a window running as administrator came to the front?).");
        }

        return release;
    }

    private unsafe nint HookCallback(int nCode, nint wParam, nint lParam)
    {
        try
        {
            // A callback that arrives after the hook's removal (queued before it) lets the key pass.
            if (nCode >= 0 && hookHandle != 0 && held.Count < MaximumHeldKeys)
            {
                var data = (KBDLLHOOKSTRUCT*)lParam;
                if (Holds(data->flags, (nint)data->dwExtraInfo))
                {
                    held.Add(new HeldKey(data->vkCode, data->scanCode, data->flags));
                    return 1;
                }
            }
        }
        catch (Exception ex)
        {
            // Never let an exception unwind into user32's hook dispatcher.
            AppLog.Error("The paste's key guard hook failed.", ex);
        }

        return CallNextHookEx(0, nCode, wParam, lParam);
    }
}
