using System.Diagnostics;
using BetterClipboard.Core.Diagnostics;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

public enum PasteOutcome
{
    Pasted,

    NoTarget,

    NotForeground,

    /// <summary>It runs as administrator, and Windows drops keys sent to it. The item is on the clipboard.</summary>
    TargetElevated,

    InjectionFailed,
}

public static class PasteInjector
{
    /// <summary>Browsers and Office give their box the keyboard a moment after the window came to the front; keys sent earlier go nowhere.</summary>
    public static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(40);

    /// <summary>Pastes once the window is in front and takes keys. When the user went elsewhere meanwhile, nothing is sent.</summary>
    public static async Task<PasteOutcome> PasteIntoWithOutcomeAsync(
        nint target, long activatedAt = 0, PasteTimeline? timeline = null, CancellationToken cancellationToken = default)
    {
        if (target == 0 || !IsWindow(target))
        {
            return PasteOutcome.NoTarget;
        }

        // What the user types from now until Ctrl is up is held back and typed after the paste.
        var guard = ProcessIntegrity.IsAboveCurrent(target) ? null : PasteKeyGuard.TryGetShared();
        bool guarding = guard is not null && await guard.EngageAsync().ConfigureAwait(false);
        try
        {
            return await PasteGuardedAsync(target, activatedAt, timeline, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // After the paste's Ctrl is up (PasteGuardedAsync releases it on every path): the held keys follow it.
            if (guarding)
            {
                var release = await guard!.ReleaseAsync().ConfigureAwait(false);
                if (timeline is not null)
                {
                    timeline.KeysHeldBack += release.Held;
                }
            }
        }
    }

    /// <param name="timeline">Null when nobody measures.</param>
    private static async Task<PasteOutcome> PasteGuardedAsync(
        nint target, long activatedAt, PasteTimeline? timeline, CancellationToken cancellationToken)
    {
        if (activatedAt == 0 || !ForegroundHelper.IsForeground(target))
        {
            ForegroundHelper.Activate(target);
            activatedAt = Stopwatch.GetTimestamp();
        }

        if (!await ForegroundHelper.WaitForForegroundAsync(target, TimeSpan.FromMilliseconds(600), cancellationToken).ConfigureAwait(false))
        {
            AppLog.Warn("Paste target did not become foreground; item left on the clipboard only.");
            return PasteOutcome.NotForeground;
        }

        if (ProcessIntegrity.IsAboveCurrent(target))
        {
            AppLog.Info("Not pasted: the target window runs as administrator, and Windows drops keys sent to it from BetterClipboard. The item is on the clipboard.");
            return PasteOutcome.TargetElevated;
        }

        // Not on the caller's thread, because it waits.
        var settleLeft = SettleTime - Stopwatch.GetElapsedTime(activatedAt);
        nint keyboardWindow = InputThreadWatch.KeyboardWindow(target);
        await Task.Run(() => InputThreadWatch.WaitUntilReady(keyboardWindow, settleLeft, cancellationToken), cancellationToken).ConfigureAwait(false);
        timeline?.Mark("ready");

        // The wait can last a second, and the user may have gone elsewhere. Windows sometimes says for a moment that no window is
        // in front; that does not count.
        if (ForegroundHelper.IsAnotherWindowInForeground(target))
        {
            AppLog.Info("Not pasted: another window came to the front while the paste waited for its window. The item is on the clipboard.");
            return PasteOutcome.NotForeground;
        }

        KeyboardInput.ReleaseModifiers();
        var keys = PasteKeys.For(ShellSurfaces.ClassNameOf(InputThreadWatch.KeyboardWindow(target)));
        bool injected = false;
        try
        {
            injected = KeyboardInput.Press(keys);
            timeline?.Mark("sent");
            if (injected)
            {
                // Ctrl or Shift stays down until the other key was taken. Asked again who has the keyboard, because that may have changed.
                nint takenBy = InputThreadWatch.KeyboardWindow(target);
                var held = await Task.Run(() => InputThreadWatch.WaitUntilTaken(takenBy, cancellationToken), cancellationToken).ConfigureAwait(false);
                if (timeline is not null)
                {
                    timeline.ControlHeld = held.Waited;
                    timeline.ControlHeldUntilTaken = held.Done;
                }
            }
        }
        finally
        {
            // On every way out: a Ctrl left down would turn everything the user types into shortcuts.
            KeyboardInput.Release(keys);
        }

        if (!injected)
        {
            AppLog.Warn("The keys of a paste were blocked (fewer events injected than sent).");
            return PasteOutcome.InjectionFailed;
        }

        return PasteOutcome.Pasted;
    }
}
