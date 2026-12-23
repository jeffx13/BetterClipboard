using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Shells;
using BetterClipboard.Windows.Interop;
using BetterClipboard.Windows.Shell;

namespace BetterClipboard.Windows.Integrations;

/// <summary>Keeps the commands typed in cmd windows beyond the life of the window.</summary>
public sealed class CmdHistorySource : IAsyncDisposable
{
    public static readonly TimeSpan ScanInterval = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan FreshFor = TimeSpan.FromSeconds(2);

    private static readonly TimeSpan HelperTimeout = TimeSpan.FromSeconds(3);

    private const int MaxParallelReads = 4;

    private readonly ClipHistoryService history;
    private readonly Func<bool> isPaused;
    private readonly string helperPath;
    private readonly TimeProvider time;
    private readonly SemaphoreSlim gate = new(1, 1);

    private readonly Dictionary<(uint ProcessId, long StartTicks), IReadOnlyList<string>> lastReads = [];

    private string? savedWindows;

    private IReadOnlyList<KeptCommand>? kept;

    /// <summary>Each window by itself, because its commands are put into the list by the window's own order.</summary>
    private IReadOnlyList<IReadOnlyList<string>> openWindowCommands = [];

    private DateTimeOffset lastRead = DateTimeOffset.MinValue;
    private Timer? timer;
    private bool disposed;

    public CmdHistorySource(ClipHistoryService history, Func<bool> isPaused, string helperPath, TimeProvider? time = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(helperPath);
        this.history = history;
        this.isPaused = isPaused;
        this.helperPath = helperPath;
        this.time = time ?? TimeProvider.System;
        history.ForgottenChanged += OnForgottenChanged;
    }

    public event EventHandler? StatusChanged;

    public bool IsRunning => timer is not null;

    public async Task SetEnabledAsync(bool enabled)
    {
        if (disposed)
        {
            return;
        }

        if (enabled && timer is null)
        {
            timer = new Timer(_ => _ = ReadAsync("timer", CancellationToken.None), null, TimeSpan.Zero, ScanInterval);
            AppLog.Info("Reading Command Prompt windows' history (the Cmd tab).");
        }
        else if (!enabled && timer is not null)
        {
            await timer.DisposeAsync();
            timer = null;
            AppLog.Info("Cmd tab switched off; the kept Command Prompt commands stay.");
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The list in memory as well: the next reading would write it back. Commands of open windows still show.</summary>
    public async Task ForgetKeptAsync()
    {
        if (disposed)
        {
            return;
        }

        await gate.WaitAsync();
        try
        {
            kept = [];
            await history.SetStateValueAsync(CmdHistory.KeptStateName, string.Empty);
            AppLog.Info("The kept Command Prompt commands were deleted from Settings; open windows are read on.");
        }
        catch (Exception ex) when (ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            AppLog.Warn($"Deleting the kept Command Prompt commands failed ({ex.GetType().Name}).");
        }
        finally
        {
            gate.Release();
        }

        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Without this, the text of a forgotten command would stay stored, although no list shows it.</summary>
    private async void OnForgottenChanged(object? sender, EventArgs e)
    {
        try
        {
            await gate.WaitAsync();
            try
            {
                await LoadKeptAsync();
            }
            finally
            {
                gate.Release();
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Taking forgotten commands off the Command Prompt list failed ({ex.GetType().Name}).");
        }
    }

    /// <summary>Takes what was forgotten since off the kept list, also while recording is paused.</summary>
    /// <returns>The fingerprints of everything forgotten.</returns>
    private async Task<IReadOnlySet<string>> LoadKeptAsync()
    {
        kept ??= CmdHistory.ParseKept(await history.GetStateValueAsync(CmdHistory.KeptStateName));
        var forgotten = await history.GetForgottenFingerprintsAsync();
        var rest = CmdHistory.Without(kept, forgotten);
        if (rest.Count < kept.Count)
        {
            await history.SetStateValueAsync(CmdHistory.KeptStateName, CmdHistory.FormatKept(rest));
            kept = rest;
        }

        return forgotten;
    }

    /// <summary>Reads the windows first, unless that was just done.</summary>
    public async Task<IReadOnlyList<ShellCommand>> GetCommandsAsync(CancellationToken cancellationToken)
    {
        if (time.GetUtcNow() - lastRead > FreshFor)
        {
            await ReadAsync("tab", cancellationToken);
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            var list = kept ?? [];

            // Open windows also hold what was typed while recording is paused or was deleted in Settings. It shows as long as the
            // window is open and does not count again.
            var now = time.GetUtcNow();
            foreach (var window in openWindowCommands)
            {
                list = CmdHistory.Remember(list, window, typedAgain: false, now);
            }

            return list.Select(c => new ShellCommand(ShellKind.Cmd, c.Text, c.Count, c.LastSeen, ShellSources.CmdName)).ToList();
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Never throws.</summary>
    public async Task ReadAsync(string reason, CancellationToken cancellationToken)
    {
        if (disposed)
        {
            return;
        }

        await gate.WaitAsync(cancellationToken);
        try
        {
            var forgotten = await LoadKeptAsync();
            if (savedWindows is null)
            {
                // Windows read before a restart are not new ones.
                savedWindows = await history.GetStateValueAsync(CmdHistory.WindowsStateName) ?? string.Empty;
                foreach (var (window, fingerprints) in CmdHistory.ParseWindows(savedWindows))
                {
                    lastReads.TryAdd(window, fingerprints);
                }
            }

            var windows = FindInteractiveCmdWindows();
            var reads = await ReadWindowsAsync(windows);
            var now = time.GetUtcNow();
            var next = kept!;
            var open = new List<IReadOnlyList<string>>();
            var seen = new HashSet<(uint, long)>();
            foreach (var (window, commands) in reads)
            {
                seen.Add(window);
                open.Add(commands);
                next = lastReads.TryGetValue(window, out var previous)
                    ? CmdHistory.Remember(next, CmdHistory.NewSinceRead(previous, commands), typedAgain: true, now)
                    : CmdHistory.Remember(next, commands, typedAgain: false, now);
                lastReads[window] = commands.Select(CmdHistory.Fingerprint).ToList();
            }

            // Windows that closed: their last read is all there will ever be.
            foreach (var gone in lastReads.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                lastReads.Remove(gone);
            }

            openWindowCommands = open;
            lastRead = now;
            next = CmdHistory.Without(next, forgotten);
            bool changed = !SameList(kept!, next);
            if (changed && !isPaused())
            {
                await history.SetStateValueAsync(CmdHistory.KeptStateName, CmdHistory.FormatKept(next));
                kept = next;

                // Counts only, never a command.
                AppLog.Info($"Command Prompt history read ({reason}): {windows.Count} window(s), {kept.Count} command(s) kept.");
                StatusChanged?.Invoke(this, EventArgs.Empty);
            }

            // After the list: if that failed, the commands are found again. Written while paused, too, so that what was typed then
            // is not stored after a restart; it holds only hashes.
            var memory = CmdHistory.FormatWindows(lastReads);
            if (!string.Equals(memory, savedWindows, StringComparison.Ordinal))
            {
                await history.SetStateValueAsync(CmdHistory.WindowsStateName, memory);
                savedWindows = memory;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn($"Reading Command Prompt windows' history failed ({ex.GetType().Name}: {ex.Message}).");
        }
        finally
        {
            gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        history.ForgottenChanged -= OnForgottenChanged;
        if (timer is not null)
        {
            await timer.DisposeAsync();
            timer = null;
        }

        await gate.WaitAsync();
        gate.Release();
    }

    private static List<(uint ProcessId, long StartTicks)> FindInteractiveCmdWindows()
    {
        var processes = SnapshotProcesses();
        uint session = NativeMethods.ProcessIdToSessionId((uint)Environment.ProcessId, out var own) ? own : uint.MaxValue;
        var windows = new List<(uint, long)>();
        foreach (var (pid, info) in processes)
        {
            if (!info.Name.Equals(ConsoleCommandHistory.CmdExeName, StringComparison.OrdinalIgnoreCase)
                || !NativeMethods.ProcessIdToSessionId(pid, out var processSession) || processSession != session
                || !InteractiveConsoles.IsInteractive(pid, processes))
            {
                continue;
            }

            try
            {
                using var process = Process.GetProcessById((int)pid);
                windows.Add((pid, process.StartTime.ToUniversalTime().Ticks));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                // Exited meanwhile, or not ours to query: nothing to read.
            }
        }

        return windows;
    }

    private static unsafe Dictionary<uint, (string Name, uint Parent)> SnapshotProcesses()
    {
        var processes = new Dictionary<uint, (string, uint)>();
        nint snapshot = NativeMethods.CreateToolhelp32Snapshot(NativeMethods.TH32CS_SNAPPROCESS, 0);
        if (snapshot == NativeMethods.INVALID_HANDLE_VALUE)
        {
            return processes;
        }

        try
        {
            var entry = new NativeMethods.PROCESSENTRY32W { dwSize = (uint)sizeof(NativeMethods.PROCESSENTRY32W) };
            for (bool more = NativeMethods.Process32First(snapshot, ref entry); more; more = NativeMethods.Process32Next(snapshot, ref entry))
            {
                processes[entry.th32ProcessID] = (new string(entry.szExeFile), entry.th32ParentProcessID);
            }
        }
        finally
        {
            NativeMethods.CloseHandle(snapshot);
        }

        return processes;
    }

    private async Task<List<((uint, long) Window, IReadOnlyList<string> Commands)>> ReadWindowsAsync(List<(uint ProcessId, long StartTicks)> windows)
    {
        var results = new List<((uint, long), IReadOnlyList<string>)>();
        using var throttle = new SemaphoreSlim(MaxParallelReads);
        var tasks = windows.Select(async window =>
        {
            await throttle.WaitAsync();
            try
            {
                var commands = await ReadWithHelperAsync(window.ProcessId);
                if (commands is not null)
                {
                    lock (results)
                    {
                        results.Add((window, commands));
                    }
                }
            }
            finally
            {
                throttle.Release();
            }
        });
        await Task.WhenAll(tasks);
        return results;
    }

    /// <returns>Oldest first; null when it could not be read in time.</returns>
    private async Task<IReadOnlyList<string>?> ReadWithHelperAsync(uint processId)
    {
        string pipeName = $"BetterClipboard.Console.{Guid.NewGuid():N}";
        using var timeout = new CancellationTokenSource(HelperTimeout);
        QuietProcess? helper = null;
        try
        {
            using var pipe = new NamedPipeServerStream(
                pipeName, PipeDirection.In, maxNumberOfServerInstances: 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            helper = QuietProcess.Start(
                helperPath, string.Create(CultureInfo.InvariantCulture, $"{ConsoleCommandHistory.HelperSwitch} {processId} {pipeName}"), Environment.SystemDirectory);
            await pipe.WaitForConnectionAsync(timeout.Token);
            using var answer = new MemoryStream();
            await pipe.CopyToAsync(answer, timeout.Token);
            return ConsoleCommandHistory.Decode(answer.ToArray());
        }
        catch (OperationCanceledException)
        {
            AppLog.Warn("A Command Prompt history helper did not finish in time and was ended.");
            helper?.Kill();
            return null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Starting a Command Prompt history helper failed: {ex.Message}");
            helper?.Kill();
            return null;
        }
        finally
        {
            helper?.Dispose();
        }
    }

    private static bool SameList(IReadOnlyList<KeptCommand> a, IReadOnlyList<KeptCommand> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First == p.Second);
}
