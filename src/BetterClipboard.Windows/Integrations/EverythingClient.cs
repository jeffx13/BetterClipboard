using System.Runtime.InteropServices;
using BetterClipboard.Core.Everything;
using BetterClipboard.Windows.Interop;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Integrations;

/// <summary>
/// Talks to a running Everything through its window messages and only reads. It has one query at a time for each window and drops
/// the one before without an answer.
/// </summary>
public sealed class EverythingClient : IDisposable
{
    /// <summary>For tests: another instance of Everything than the user's.</summary>
    private const string InstanceVariable = "BETTERCLIPBOARD_EVERYTHING_INSTANCE";

    /// <summary>A working one answers at once, a hung one never.</summary>
    private const uint StateTimeoutMs = 500;

    private const uint SendTimeoutMs = 2000;

    private readonly MessageWindowThread window;
    private readonly IReadOnlyList<string> instances;
    private readonly Func<uint, ProgramCheck> verifyOwner;
    private readonly Lock gate = new();
    private PendingQuery? pending;
    private uint nextReplyId;
    private bool disposed;

    public EverythingClient(IReadOnlyList<string>? instances = null, Func<uint, ProgramCheck>? verifyOwner = null)
    {
        this.instances = instances ?? (IsInstanceOverridden ? [Environment.GetEnvironmentVariable(InstanceVariable)!.Trim()] : ["", "1.5a"]);
        this.verifyOwner = verifyOwner ?? SignedProgram.Everything.CheckProcess;
        window = new MessageWindowThread("Everything", messageOnly: true) { MessageHandler = OnMessage };

        // Lets an Everything with fewer rights answer when BetterClipboard runs as administrator.
        _ = window.InvokeAsync(() => ChangeWindowMessageFilterEx(window.Handle, WM_COPYDATA, MSGFLT_ALLOW, 0));
    }

    /// <summary>Then the user's own installation is not looked at either.</summary>
    public static bool IsInstanceOverridden => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(InstanceVariable));

    /// <summary>Blocks for a moment when Everything hangs, so not on the UI thread.</summary>
    public EverythingStatus GetStatus()
    {
        foreach (string instance in instances)
        {
            nint found = FindWindow(EverythingIpc.WindowClassFor(instance), null);
            if (found == 0)
            {
                continue;
            }

            GetWindowThreadProcessId(found, out uint processId);
            var program = verifyOwner(processId);
            if (!program.IsTrusted)
            {
                return new(EverythingState.Untrusted, instance, found, processId, null, program.Problem);
            }

            bool answered = SendMessageTimeout(found, EverythingIpc.WmIpc, (nint)EverythingIpc.IsDbLoaded, 0, SMTO_ABORTIFHUNG, StateTimeoutMs, out nint loaded) != 0;
            return new(
                !answered ? EverythingState.NotResponding : loaded == 1 ? EverythingState.Ready : EverythingState.Loading,
                instance, found, processId, program.ExecutablePath, null);
        }

        return EverythingStatus.NotRunning;
    }

    /// <exception cref="IOException">It did not take the query.</exception>
    /// <exception cref="TimeoutException">It took it and gave no answer in time.</exception>
    /// <exception cref="FormatException">Its answer cannot be read.</exception>
    public async Task<IReadOnlyList<EverythingPick>> QueryAsync(EverythingStatus status, string search, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (status.State != EverythingState.Ready)
        {
            throw new InvalidOperationException($"Everything is not ready ({status.State}).");
        }

        var query = new PendingQuery(Interlocked.Increment(ref nextReplyId));
        PendingQuery? previous;
        lock (gate)
        {
            previous = pending;
            pending = query;
        }

        // Everything drops the one before by itself; who waits for it must not wait until the time is up.
        previous?.Completion.TrySetCanceled();
        try
        {
            // Off the caller's thread, because sending blocks until Everything has taken the query.
            var bytes = EverythingIpc.EncodeQuery(window.Handle, query.ReplyId, search);
            if (!await Task.Run(() => SendCopyData(status.Window, EverythingIpc.CopyDataQuery2W, bytes), cancellationToken).ConfigureAwait(false))
            {
                throw new IOException("Everything did not take the query.");
            }

            return EverythingIpc.DecodeReply(await query.Completion.Task.WaitAsync(timeout, cancellationToken).ConfigureAwait(false));
        }
        finally
        {
            lock (gate)
            {
                if (ReferenceEquals(pending, query))
                {
                    pending = null;
                }
            }
        }
    }

    /// <summary>Also lets Everything come to the front, which only the program in front may allow.</summary>
    public bool RunCommandLine(EverythingStatus status, string commandLine)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (status.ExecutablePath is null)
        {
            return false;
        }

        _ = AllowSetForegroundWindow(status.ProcessId);
        return SendCopyData(status.Window, EverythingIpc.CopyDataCommandLineUtf8, EverythingIpc.EncodeCommandLine(commandLine));
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        PendingQuery? last;
        lock (gate)
        {
            last = pending;
            pending = null;
        }

        last?.Completion.TrySetCanceled();
        window.Dispose();
    }

    /// <returns>Null for a message that is no answer.</returns>
    private unsafe nint? OnMessage(uint msg, nint wParam, nint lParam)
    {
        if (msg != WM_COPYDATA || lParam == 0)
        {
            return null;
        }

        var data = (COPYDATASTRUCT*)lParam;
        PendingQuery? query;
        lock (gate)
        {
            query = pending;
        }

        // Anything else is a late answer to a query that was replaced or given up.
        if (query is not null && data->dwData == query.ReplyId)
        {
            query.Completion.TrySetResult(new ReadOnlySpan<byte>((void*)data->lpData, checked((int)data->cbData)).ToArray());
        }

        return 1;
    }

    private unsafe bool SendCopyData(nint everything, uint command, byte[] bytes)
    {
        fixed (byte* payload = bytes)
        {
            var copy = new COPYDATASTRUCT { dwData = command, cbData = (uint)bytes.Length, lpData = (nint)payload };
            return SendMessageTimeout(everything, WM_COPYDATA, window.Handle, (nint)(&copy), SMTO_ABORTIFHUNG, SendTimeoutMs, out nint taken) != 0 && taken != 0;
        }
    }

    private sealed record PendingQuery(uint ReplyId)
    {
        public TaskCompletionSource<byte[]> Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

public enum EverythingState
{
    NotRunning,

    /// <summary>The window belongs to a program that is not the real Everything; it is asked nothing.</summary>
    Untrusted,

    NotResponding,

    /// <summary>Running, but it would answer only after its index is loaded.</summary>
    Loading,

    Ready,
}

/// <param name="Instance">Empty for the one without a name; null when none runs.</param>
/// <param name="ExecutablePath">Null unless it is the real one.</param>
/// <param name="Problem">Why it is not the real one; null when it is.</param>
public sealed record EverythingStatus(EverythingState State, string? Instance, nint Window, uint ProcessId, string? ExecutablePath, string? Problem)
{
    public static EverythingStatus NotRunning { get; } = new(EverythingState.NotRunning, null, 0, 0, null, null);
}
