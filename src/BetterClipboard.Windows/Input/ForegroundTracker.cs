using System.Runtime.InteropServices;
using BetterClipboard.Core.Diagnostics;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>
/// Reports each window of another app the user goes to, so that a pinned panel pastes into the last one. Start it on a thread with
/// a message loop; the reports come back on that thread, and it must also stop it.
/// </summary>
public sealed class ForegroundTracker : IDisposable
{
    private static readonly string[] ShellSurfaceClasses =
    [
        "Shell_TrayWnd",
        "Shell_SecondaryTrayWnd",
        "NotifyIconOverflowWindow",
        "TopLevelWindowForOverflowXamlIsland",
        "Windows.UI.Core.CoreWindow",
        "XamlExplorerHostIslandWindow",
        "MultitaskingViewFrame",
        "TaskSwitcherWnd",
        "TaskListThumbnailWnd",
        "ForegroundStaging",
    ];

    private readonly Action<nint> onWindow;

    private readonly WinEventProc callback;
    private readonly nint callbackPointer;
    private nint hook;

    public ForegroundTracker(Action<nint> onWindow)
    {
        this.onWindow = onWindow;
        callback = OnWinEvent;
        callbackPointer = Marshal.GetFunctionPointerForDelegate(callback);
    }

    public bool IsRunning => hook != 0;

    public bool Start()
    {
        if (hook == 0)
        {
            hook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, 0, callbackPointer, 0, 0, WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS);
        }

        return hook != 0;
    }

    public void Stop()
    {
        if (hook != 0)
        {
            nint installed = hook;
            hook = 0;
            UnhookWinEvent(installed);
        }
    }

    public void Dispose() => Stop();

    public static bool IsShellSurface(string? className) =>
        !string.IsNullOrEmpty(className) && ShellSurfaceClasses.Contains(className, StringComparer.OrdinalIgnoreCase);

    private void OnWinEvent(nint hook, uint eventType, nint hwnd, int idObject, int idChild, uint eventThread, uint eventTime)
    {
        try
        {
            // A report sent before Stop can still arrive after it.
            bool current = this.hook != 0 && hook == this.hook && eventType == EVENT_SYSTEM_FOREGROUND && hwnd != 0 && idObject == OBJID_WINDOW;
            if (current && !ShellSurfaces.IsShellWindow(hwnd))
            {
                onWindow(hwnd);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Following the foreground window failed: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
