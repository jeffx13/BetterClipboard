using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Windows.Shell;
using Microsoft.Win32.SafeHandles;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Diagnostics;

/// <summary>
/// Starts the app again after a crash or a freeze. A second, idle process of the same program waits for the app's end; the app it
/// starts again brings a watcher of its own and hands it the times of the recent crashes.
/// </summary>
public sealed class CrashWatch : IDisposable
{
    /// <summary>Exit code of a start that failed; it counts as a crash.</summary>
    public const int StartFailed = unchecked((int)0xE0BC0001);

    /// <summary>Precedes the crash times on the command line of an app started again.</summary>
    public const string CrashesSwitch = "--crashes";

    private const string WatchSwitch = "--watch-app";
    private const int CrashesToGiveUp = 5;
    private const int MissedBeatsOfAFreeze = 12;
    private static readonly TimeSpan CrashWindow = TimeSpan.FromMinutes(10);

    private readonly EventWaitHandle beat;
    private readonly QuietProcess watcher;

    private CrashWatch(EventWaitHandle beat, QuietProcess watcher)
    {
        this.beat = beat;
        this.watcher = watcher;
    }

    /// <summary>How often the app shows that it still answers (<see cref="Beat"/>).</summary>
    public static TimeSpan BeatInterval { get; } = TimeSpan.FromSeconds(5);

    public static CrashWatch Start(string programPath, string? crashes)
    {
        string name = $@"Local\BetterClipboard.Beat.{Guid.NewGuid():N}";
        var beat = new EventWaitHandle(false, EventResetMode.AutoReset, name);
        try
        {
            return new CrashWatch(beat, QuietProcess.Start(programPath, $"{WatchSwitch} {Environment.ProcessId} {name} {crashes}", Environment.SystemDirectory));
        }
        catch
        {
            beat.Dispose();
            throw;
        }
    }

    public void Beat() => beat.Set();

    /// <summary>Ends the watcher: from here on, the app's end is meant.</summary>
    public void Dispose()
    {
        watcher.Kill();
        watcher.Dispose();
        beat.Dispose();
    }

    public static bool IsWatcher(IReadOnlyList<string> args) => args.Count >= 3 && args[0] == WatchSwitch;

    public static int RunWatcher(IReadOnlyList<string> args, Func<bool> startAgainAnyway)
    {
        try
        {
            using var beat = EventWaitHandle.OpenExisting(args[2]);
            using var app = Process.GetProcessById(int.Parse(args[1], CultureInfo.InvariantCulture));
            nint tray = 0;
            if (WaitForCrash(app, beat, BeatInterval, () => tray = tray == 0 ? TrayIcon.FindWindowOf(app.Id) : tray) is not { } what || IsSessionEnding)
            {
                return 0;
            }

            TrayIcon.RemoveLeftover(tray);
            long[] crashes = WithCrashAt(DateTimeOffset.UtcNow.ToUnixTimeSeconds(), args.Count > 3 ? args[3] : null);
            AppLog.Warn($"BetterClipboard (process {app.Id}) {what}: crash {crashes.Length} within {CrashWindow.TotalMinutes} minutes.");
            string again = $"{CrashesSwitch} {string.Join(',', crashes)}";
            if (crashes.Length >= CrashesToGiveUp)
            {
                if (!startAgainAnyway())
                {
                    return 0;
                }

                again = string.Empty;
            }

            QuietProcess.Start(Environment.ProcessPath!, $"{StartupRegistration.BackgroundSwitch} {again}", AppContext.BaseDirectory).Dispose();
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or Win32Exception or WaitHandleCannotBeOpenedException or UnauthorizedAccessException)
        {
            AppLog.Warn($"The crash watcher stopped: {ex.Message}");
            return 1;
        }
    }

    /// <returns>What happened when it crashed or froze; null when it ended on purpose or was ended.</returns>
    internal static string? WaitForCrash(Process app, WaitHandle beat, TimeSpan beatInterval, Action? onBeat = null)
    {
        using var ended = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(app.Handle, ownsHandle: false) };
        WaitHandle[] waits = [ended, beat];

        // Counting waits instead of time leaves out the hours the PC slept.
        int? missed = null;
        while (true)
        {
            switch (WaitHandle.WaitAny(waits, beatInterval + (beatInterval / 4)))
            {
                case 0:
                    return IsCrash(app.ExitCode) ? string.Create(CultureInfo.InvariantCulture, $"crashed (0x{app.ExitCode:X8})") : null;
                case 1:
                    missed = 0;
                    onBeat?.Invoke();
                    break;
                default:
                    if (++missed >= MissedBeatsOfAFreeze && !(CheckRemoteDebuggerPresent(app.Handle, out bool debugged) && debugged))
                    {
                        app.Kill();
                        app.WaitForExit();
                        return "stopped responding and was ended";
                    }

                    break;
            }
        }
    }

    internal static bool IsCrash(int exitCode) => exitCode < 0 && exitCode is not (-1 or unchecked((int)0xC000013A));

    /// <summary>The Unix times of the recent crashes with a new one.</summary>
    internal static long[] WithCrashAt(long now, string? earlier) =>
    [
        .. (earlier ?? string.Empty).Split(',')
            .Select(text => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long time) ? time : 0)
            .Where(time => now - time < CrashWindow.TotalSeconds),
        now,
    ];

    private static bool IsSessionEnding => GetSystemMetrics(SM_SHUTTINGDOWN) != 0;
}
