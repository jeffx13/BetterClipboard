using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Diagnostics;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Cli;

/// <summary>
/// The app's side of <c>bclip</c>: a named pipe only this user's programs on this PC can open. The first one is created as the
/// first of its name, so that no other process can have taken the name. The user is set as the owner, because bclip checks that,
/// also from an elevated terminal.
/// </summary>
public sealed class CliPipeServer : IAsyncDisposable
{
    /// <summary>Several at once, because <c>bclip wait</c> keeps one busy.</summary>
    private const int MaxInstances = 8;

    private readonly Func<CliRequest, CancellationToken, Task<CliResponse>> handler;
    private readonly PipeSecurity security = CreateSecurity();
    private readonly CancellationTokenSource shutdown = new();
    private readonly ConcurrentDictionary<Task, byte> connections = new();
    private Task? acceptLoop;

    public CliPipeServer(string pipeName, Func<CliRequest, CancellationToken, Task<CliResponse>> handler)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);
        PipeName = pipeName;
        this.handler = handler;
    }

    public string PipeName { get; }

    public void Start()
    {
        if (acceptLoop is not null)
        {
            throw new InvalidOperationException("The command-line server is already running.");
        }

        var first = CreateInstance(firstInstance: true);
        acceptLoop = Task.Run(() => AcceptLoopAsync(first));
    }

    public async ValueTask DisposeAsync()
    {
        await shutdown.CancelAsync().ConfigureAwait(false);
        var pending = connections.Keys.ToList();
        if (acceptLoop is not null)
        {
            pending.Add(acceptLoop);
        }

        try
        {
            await Task.WhenAll(pending).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            AppLog.Warn("Command-line connections did not finish within 5 s of shutdown.");
        }

        shutdown.Dispose();
    }

    private static PipeSecurity CreateSecurity()
    {
        var user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("The process token has no user SID.");
        var security = new PipeSecurity();
        security.SetOwner(user);

        // Synchronize: a client needs it to open the pipe. ReadPermissions: it checks the owner.
        security.AddAccessRule(new PipeAccessRule(user, PipeAccessRights.ReadWrite | PipeAccessRights.CreateNewInstance | PipeAccessRights.Synchronize, AccessControlType.Allow));
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null), PipeAccessRights.FullControl, AccessControlType.Deny));
        return security;
    }

    private NamedPipeServerStream CreateInstance(bool firstInstance) =>
        NamedPipeServerStreamAcl.Create(
            PipeName,
            PipeDirection.InOut,
            MaxInstances,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | (firstInstance ? PipeOptions.FirstPipeInstance : PipeOptions.None),
            // Without buffers every write waits until the other side reads.
            inBufferSize: PipeBufferBytes,
            outBufferSize: PipeBufferBytes,
            security);

    private const int PipeBufferBytes = 64 * 1024;

    private async Task AcceptLoopAsync(NamedPipeServerStream first)
    {
        NamedPipeServerStream? listener = first;
        while (listener is not null)
        {
            try
            {
                await listener.WaitForConnectionAsync(shutdown.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                await listener.DisposeAsync().ConfigureAwait(false);
                return;
            }
            catch (IOException ex)
            {
                // A client that connected and vanished at once; keep serving.
                AppLog.Warn($"Command-line connection failed: {ex.Message}");
                await listener.DisposeAsync().ConfigureAwait(false);
                listener = await CreateWhenAvailableAsync().ConfigureAwait(false);
                continue;
            }

            // A copy, because the lambda may start after listener has become the next pipe.
            var connected = listener;
            var connection = Task.Run(() => ServeAsync(connected));
            connections[connection] = 0;
            _ = connection.ContinueWith(done => connections.TryRemove(done, out _), TaskScheduler.Default);

            // A fresh instance right away, so the next client can connect while this one is served.
            listener = await CreateWhenAvailableAsync().ConfigureAwait(false);
        }
    }

    /// <returns>Null when the app ends.</returns>
    private async Task<NamedPipeServerStream?> CreateWhenAvailableAsync()
    {
        while (!shutdown.IsCancellationRequested)
        {
            try
            {
                return CreateInstance(firstInstance: false);
            }
            catch (IOException)
            {
                // ERROR_PIPE_BUSY: every instance is serving a client; one will free up soon.
                try
                {
                    await Task.Delay(50, shutdown.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return null;
                }
            }
        }

        return null;
    }

    private async Task ServeAsync(NamedPipeServerStream pipe)
    {
        await using (pipe.ConfigureAwait(false))
        {
            using var connection = CancellationTokenSource.CreateLinkedTokenSource(shutdown.Token);
            try
            {
                var line = await CliWire.ReadLineAsync(pipe, CliEndpoint.MaxMessageBytes, connection.Token).ConfigureAwait(false);
                if (line is null)
                {
                    return;
                }

                // The client sends nothing more, so this only ends when it hangs up, and that cancels the work.
                var hangUp = pipe.ReadAsync(new byte[1], connection.Token).AsTask();
                _ = hangUp.ContinueWith(_ => TryCancel(connection), TaskScheduler.Default);

                var response = await HandleAsync(line, pipe, connection.Token).ConfigureAwait(false);
                if (response is null)
                {
                    return; // client gone or shutting down: nobody to answer
                }

                await CliWire.WriteLineAsync(pipe, CliJson.Serialize(response), shutdown.Token).ConfigureAwait(false);
                await hangUp.WaitAsync(TimeSpan.FromSeconds(5), shutdown.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or TimeoutException or ObjectDisposedException)
            {
                // Client vanished, shutdown, or a client that never closed: nothing more to do.
            }
            catch (InvalidDataException ex)
            {
                // Oversized or non-UTF-8 request: answer once, best effort.
                await TryWriteAsync(pipe, CliResponse.Fail(CliErrorCodes.BadRequest, ex.Message)).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // One failed connection must not end the loop that accepts them.
                AppLog.Error("Command-line connection failed unexpectedly.", ex);
                await TryWriteAsync(pipe, CliResponse.Fail(CliErrorCodes.Internal, ex.Message)).ConfigureAwait(false);
            }
        }
    }

    /// <returns>Null when the client hung up.</returns>
    private async Task<CliResponse?> HandleAsync(string line, NamedPipeServerStream pipe, CancellationToken cancellationToken)
    {
        CliRequest request;
        try
        {
            request = CliJson.DeserializeRequest(line);
        }
        catch (JsonException ex)
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, $"Malformed request: {ex.Message}");
        }

        // Audit trail: which program used the clipboard history, never what it read.
        AppLog.Info($"Command line: {request.Command} (client {DescribeClient(pipe)}).");
        try
        {
            return await handler(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static string DescribeClient(NamedPipeServerStream pipe)
    {
        if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid))
        {
            return "unknown";
        }

        try
        {
            using var process = Process.GetProcessById((int)pid);
            return $"{process.ProcessName} pid {pid}";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return $"pid {pid}";
        }
    }

    private async Task TryWriteAsync(NamedPipeServerStream pipe, CliResponse response)
    {
        try
        {
            await CliWire.WriteLineAsync(pipe, CliJson.Serialize(response), shutdown.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
            // Nobody left to tell.
        }
    }

    private static void TryCancel(CancellationTokenSource connection)
    {
        try
        {
            connection.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The connection already finished.
        }
    }
}
