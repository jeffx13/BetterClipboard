using BetterClipboard.Core.Integrations;
using BetterClipboard.Windows.Interop;
using Microsoft.Win32;

namespace BetterClipboard.Windows.Integrations;

/// <param name="LastWriteUtc">When the newest command ran; Windows keeps no other time. Null until Win+R is used for the first time.</param>
public sealed record RunMruState(IReadOnlyList<string> Commands, DateTimeOffset? LastWriteUtc);

/// <summary>Reads Windows' list of Win+R commands.</summary>
public static class RunMruReader
{
    private static readonly TimeSpan SettleTime = TimeSpan.FromMilliseconds(150);

    public static RunMruState Read(string keyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(keyPath);
        if (key is null)
        {
            return new([], null);
        }

        // The time comes last, so that a list written during the reading looks as fresh as it is.
        string? Value(string name) => key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        return new(RunMru.Parse(Value("MRUList"), Value), LastWriteTime(key));
    }

    /// <summary>Windows writes the list in two steps, so this waits until it has rested for a moment.</summary>
    public static async Task<RunMruState> ReadSettledAsync(string keyPath, CancellationToken cancellationToken = default)
    {
        for (int attempt = 1; ; attempt++)
        {
            var state = Read(keyPath);

            // A time in the future means the clock was set back, so waiting would not help. Nor does it with something that keeps
            // writing, which is not the Run box.
            if (DateTimeOffset.UtcNow - state.LastWriteUtc is not { } rested || rested >= SettleTime || rested < -SettleTime || attempt == 10)
            {
                return state;
            }

            await Task.Delay(SettleTime, cancellationToken).ConfigureAwait(false);
        }
    }

    private static DateTimeOffset? LastWriteTime(RegistryKey key) =>
        NativeMethods.RegQueryInfoKey(key.Handle, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, out long time) == 0 ? new DateTimeOffset(DateTime.FromFileTimeUtc(time)) : null;
}
