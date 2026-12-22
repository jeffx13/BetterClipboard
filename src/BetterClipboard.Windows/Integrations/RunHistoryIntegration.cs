using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Integrations;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;

namespace BetterClipboard.Windows.Integrations;

/// <summary>
/// Keeps the commands of Win+R beyond the 26 that Windows remembers, and never changes Windows' list. What was run while recording
/// is paused is remembered as seen, so it is never stored. Switched off, it forgets what it has seen.
/// </summary>
public sealed class RunHistoryIntegration : IAsyncDisposable
{
    public const string SnapshotStateName = "runmru.snapshot";

    /// <summary>For tests: another key below HKEY_CURRENT_USER than Windows' own.</summary>
    private const string KeyVariable = "BETTERCLIPBOARD_RUNMRU_KEY";

    private readonly ClipHistoryService history;
    private readonly string keyPath;
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly CancellationTokenSource shutdown = new();
    private RunMruWatcher? watcher;

    /// <param name="keyPath">Null takes Windows' own.</param>
    public RunHistoryIntegration(ClipHistoryService history, string? keyPath = null)
    {
        this.history = history;
        this.keyPath = keyPath ?? Environment.GetEnvironmentVariable(KeyVariable) ?? RunMru.DefaultKeyPath;
    }

    public async Task SetEnabledAsync(bool enable)
    {
        await gate.WaitAsync(shutdown.Token).ConfigureAwait(false);
        try
        {
            if (enable == watcher is not null)
            {
                return;
            }

            if (enable)
            {
                // Before the first look, so that nothing falls between the two.
                watcher = new RunMruWatcher(keyPath, () => _ = RescanAsync());
                await StoreNewAsync().ConfigureAwait(false);
            }
            else
            {
                watcher?.Dispose();
                watcher = null;
                await history.SetStateValueAsync(SnapshotStateName, string.Empty).ConfigureAwait(false);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Failures are logged, never thrown.</summary>
    public async Task RescanAsync()
    {
        try
        {
            await gate.WaitAsync(shutdown.Token).ConfigureAwait(false);
            try
            {
                if (watcher is not null)
                {
                    await StoreNewAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // The next start finds what was not stored yet.
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Reading the Win+R history failed: {ex.Message}");
        }
    }

    /// <summary>Windows' list does not learn of commands run from the panel.</summary>
    /// <returns>Null when the rules keep it out.</returns>
    public Task<ClipEntry?> RecordRunAsync(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        return history.AddAsync(RunMru.CreateCapture(command.Trim(), DateTimeOffset.UtcNow, observedRun: true));
    }

    public async ValueTask DisposeAsync()
    {
        await shutdown.CancelAsync().ConfigureAwait(false);
        await gate.WaitAsync().ConfigureAwait(false);
        watcher?.Dispose();
        watcher = null;
        gate.Release();
    }

    private async Task StoreNewAsync()
    {
        var state = await RunMruReader.ReadSettledAsync(keyPath, shutdown.Token).ConfigureAwait(false);
        string? stored = await history.GetStateValueAsync(SnapshotStateName).ConfigureAwait(false);
        bool known = RunMru.TryParseSnapshot(stored, out var seen);
        var captures = RunMru.PlanCaptures(known ? seen : null, state.Commands, state.LastWriteUtc ?? DateTimeOffset.UtcNow);
        if (known)
        {
            foreach (var capture in captures)
            {
                await history.AddAsync(capture).ConfigureAwait(false);
            }
        }
        else if (captures.Count > 0)
        {
            await history.ImportAsync(captures).ConfigureAwait(false);
        }

        // Only now: after a failure above, the next look finds the same commands again.
        string snapshot = RunMru.FormatSnapshot(state.Commands);
        if (stored != snapshot)
        {
            await history.SetStateValueAsync(SnapshotStateName, snapshot).ConfigureAwait(false);
        }
    }
}
