using System.ComponentModel;
using System.Runtime.InteropServices;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Input;
using BetterClipboard.Windows.Interop;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>
/// Records the shortcut that is pressed while a window is in front, also one that Windows or another program answers to: the newest
/// hook gets the keys first. Keys that cannot be a shortcut keep their usual meaning.
/// </summary>
public sealed class HotkeyRecorder : IAsyncDisposable
{
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(2);

    private readonly nint owner;
    private readonly Action<HotkeyGesture> recorded;
    private readonly MessageWindowThread window = new("Shortcut recorder", messageOnly: true);
    private readonly SwallowedKeys swallowed = new();
    private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly HookProc hookProcedure;
    private nint hook;
    private volatile bool stopping;

    private HotkeyRecorder(nint owner, Action<HotkeyGesture> recorded)
    {
        this.owner = owner;
        this.recorded = recorded;
        hookProcedure = OnKey;
    }

    public static async Task<HotkeyRecorder> StartAsync(nint owner, Action<HotkeyGesture> recorded)
    {
        var recorder = new HotkeyRecorder(owner, recorded);
        try
        {
            await recorder.window.InvokeAsync(recorder.InstallHook).ConfigureAwait(false);
            return recorder;
        }
        catch
        {
            recorder.window.Dispose();
            throw;
        }
    }

    /// <summary>Waits until the recorded keys are up: repeats of Win+E would open Explorer.</summary>
    public async ValueTask DisposeAsync()
    {
        stopping = true;
        await window.InvokeAsync(ReportRelease).ConfigureAwait(false);
        await Task.WhenAny(released.Task, Task.Delay(ReleaseTimeout)).ConfigureAwait(false);
        await window.InvokeAsync(() => UnhookWindowsHookEx(hook)).ConfigureAwait(false);
        window.Dispose();
    }

    private void InstallHook()
    {
        hook = SetWindowsHookEx(WH_KEYBOARD_LL, Marshal.GetFunctionPointerForDelegate(hookProcedure), GetModuleHandle(null), 0);
        if (hook == 0)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    private void ReportRelease()
    {
        if (stopping && !swallowed.Any)
        {
            released.TrySetResult();
        }
    }

    private unsafe nint OnKey(int code, nint message, nint data)
    {
        try
        {
            if (code >= 0 && !KeyboardInput.IsOwn(*(KBDLLHOOKSTRUCT*)data))
            {
                uint key = ((KBDLLHOOKSTRUCT*)data)->vkCode;
                bool isDown = (uint)message is WM_KEYDOWN or WM_SYSKEYDOWN;
                var held = KeyboardInput.GetHeldModifiers();
                bool take = isDown && !stopping && GetForegroundWindow() == owner && HotkeyGesture.Problem(held, key) is null;
                bool swallow = swallowed.OnKey(key, isDown, take, out bool isPress);
                if (isPress)
                {
                    KeyboardInput.MaskWinAndAlt();
                    recorded(new HotkeyGesture(held, key));
                }

                ReportRelease();
                if (swallow)
                {
                    return 1;
                }
            }
        }
        catch (Exception ex)
        {
            // The caller is Windows, which would end the app.
            AppLog.Error("The shortcut recorder's hook failed.", ex);
        }

        return CallNextHookEx(0, code, message, data);
    }
}
