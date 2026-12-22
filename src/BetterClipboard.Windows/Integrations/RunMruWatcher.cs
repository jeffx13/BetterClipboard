using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Windows.Interop;
using Microsoft.Win32;

namespace BetterClipboard.Windows.Integrations;

/// <summary>
/// Reports when Windows' list of Win+R commands may have changed. While the list does not exist yet, the key above it is watched.
/// </summary>
public sealed class RunMruWatcher : IDisposable
{
    /// <summary>Only when Windows cannot announce changes.</summary>
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    private readonly string keyPath;
    private readonly Action changed;
    private readonly ManualResetEvent stop = new(false);

    /// <param name="keyPath">Below HKEY_CURRENT_USER.</param>
    /// <param name="changed">Must return quickly: the next change is only reported afterwards.</param>
    public RunMruWatcher(string keyPath, Action changed)
    {
        this.keyPath = keyPath;
        this.changed = changed;
        new Thread(Run) { IsBackground = true, Name = "Win+R history" }.Start();
    }

    public void Dispose() => stop.Set();

    private void Run()
    {
        using var signal = new AutoResetEvent(false);
        for (bool first = true; ; first = false)
        {
            // Open until the next change: closing a watched key counts as one.
            using var key = Open();
            const uint Any = NativeMethods.REG_NOTIFY_CHANGE_LAST_SET | NativeMethods.REG_NOTIFY_CHANGE_NAME;
            bool listening = key is not null && NativeMethods.RegNotifyChangeKeyValue(key.Handle, false, Any, signal.SafeWaitHandle, true) == 0;

            // After listening again, so that nothing written meanwhile is missed.
            if (!first)
            {
                changed();
            }

            if (WaitHandle.WaitAny([stop, signal], listening ? Timeout.InfiniteTimeSpan : PollInterval) == 0)
            {
                return;
            }
        }
    }

    private RegistryKey? Open()
    {
        try
        {
            return Registry.CurrentUser.OpenSubKey(keyPath) ?? Registry.CurrentUser.OpenSubKey(keyPath[..keyPath.LastIndexOf('\\')]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            AppLog.Warn($"The Win+R history cannot be watched: {ex.Message}");
            return null;
        }
    }
}
