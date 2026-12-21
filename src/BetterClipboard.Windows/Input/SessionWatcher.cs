using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Windows.Interop;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

internal sealed class SessionWatcher : IDisposable
{
    private readonly MessageWindowThread window;
    private readonly Action<string> returned;
    private readonly bool registered;

    public SessionWatcher(Action<string> returned)
    {
        this.returned = returned;
        window = new MessageWindowThread("Session Watch", messageOnly: false);
        window.MessageHandler = OnMessage;
        registered = window.InvokeAsync(() => WTSRegisterSessionNotification(window.Handle, NOTIFY_FOR_THIS_SESSION)).GetAwaiter().GetResult();
        if (!registered)
        {
            AppLog.Warn("Watching session unlocks failed; the keyboard hook is still installed again after a resume from sleep.");
        }
    }

    public void Dispose()
    {
        if (registered)
        {
            try
            {
                window.InvokeAsync(() => WTSUnRegisterSessionNotification(window.Handle)).Wait(TimeSpan.FromSeconds(2));
            }
            catch (AggregateException)
            {
            }
        }

        window.Dispose();
    }

    private nint? OnMessage(uint message, nint wParam, nint lParam)
    {
        string? why = message switch
        {
            WM_WTSSESSION_CHANGE when wParam == WTS_SESSION_UNLOCK => "session unlock",
            WM_POWERBROADCAST when wParam is PBT_APMRESUMESUSPEND or PBT_APMRESUMEAUTOMATIC => "resume from sleep",
            _ => null,
        };

        if (why is not null)
        {
            try
            {
                returned(why);
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Handling {why} failed: {ex.Message}");
            }
        }

        return null;
    }
}
