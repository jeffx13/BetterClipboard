using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;

namespace BetterClipboard.Core.Cli;

/// <summary>
/// Pipe names are visible to every user of the PC, so the name holds the user's SID only as a hash, and the session, because one
/// user can be signed in twice.
/// </summary>
public static class CliEndpoint
{
    /// <summary>2: lists and searches can be limited to a group.</summary>
    public const int ProtocolVersion = 2;

    /// <summary>The largest request the app reads. Its answers may be larger: what it stores is.</summary>
    public const int MaxMessageBytes = 64 * 1024 * 1024;

    public static string PipeName(string userSid, int sessionId, string? instanceScope = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userSid);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("BetterClipboard/CliPipe/v1:" + userSid.Trim().ToUpperInvariant()));
        var name = $"BetterClipboard.Cli.{Convert.ToHexStringLower(hash.AsSpan(0, 8))}.{sessionId}";
        return instanceScope is null ? name : $"{name}.{instanceScope}";
    }
}

/// <summary>One JSON value a line, read with a size limit: a <c>StreamReader</c> would keep an endless line in memory.</summary>
public static class CliWire
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <returns>Null when the other side closed before sending anything.</returns>
    public static async Task<string?> ReadLineAsync(Stream stream, int maxBytes, CancellationToken cancellationToken)
    {
        using var buffer = new MemoryStream();
        var chunk = new byte[16 * 1024];
        while (true)
        {
            int read = await stream.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return buffer.Length == 0 ? null : throw new IOException("The connection closed in the middle of a message.");
            }

            int newline = Array.IndexOf(chunk, (byte)'\n', 0, read);
            int take = newline >= 0 ? newline : read;
            if (buffer.Length + take > maxBytes)
            {
                throw new InvalidDataException($"Message larger than {maxBytes:N0} bytes.");
            }

            buffer.Write(chunk, 0, take);
            if (newline >= 0)
            {
                // Each side sends exactly one line and then waits, so nothing follows the newline.
                try
                {
                    return Utf8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
                }
                catch (DecoderFallbackException ex)
                {
                    throw new InvalidDataException("Message is not valid UTF-8.", ex);
                }
            }
        }
    }

    public static async Task WriteLineAsync(Stream stream, string line, CancellationToken cancellationToken)
    {
        var bytes = Utf8.GetBytes(line + "\n");
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Somebody else owns the pipe with this app's name, most likely to read along.</summary>
public sealed class CliPipeOwnerException : UnauthorizedAccessException
{
    public CliPipeOwnerException()
        : base("The BetterClipboard pipe is not owned by your Windows account; refusing to use it.")
    {
    }

    public CliPipeOwnerException(string message)
        : base(message)
    {
    }

    public CliPipeOwnerException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

public static class CliClient
{
    /// <summary>Checks who owns the pipe before anything is sent: another account can create one with this name first.</summary>
    public static async Task<CliResponse> SendAsync(string pipeName, CliRequest request, TimeSpan connectTimeout, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pipeName);

        // Not CurrentUserOnly: for an administrator .NET compares with the group BUILTIN\Administrators, and refuses the
        // user's own app.
        var options = PipeOptions.Asynchronous | (OperatingSystem.IsWindows() ? PipeOptions.None : PipeOptions.CurrentUserOnly);
        using var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, options);
        await pipe.ConnectAsync((int)Math.Clamp(connectTimeout.TotalMilliseconds, 0, int.MaxValue), cancellationToken).ConfigureAwait(false);
        VerifyServerOwner(pipe);

        // An overall deadline, so a wedged server can never hang a script or an AI agent forever.
        var deadline = ResponseTimeout(request);
        using var exchange = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        exchange.CancelAfter(deadline);
        try
        {
            await CliWire.WriteLineAsync(pipe, CliJson.Serialize(request), exchange.Token).ConfigureAwait(false);
            var line = await CliWire.ReadLineAsync(pipe, int.MaxValue, exchange.Token).ConfigureAwait(false)
                ?? throw new IOException("BetterClipboard closed the connection without answering.");
            return CliJson.DeserializeResponse(line);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException($"BetterClipboard did not answer within {deadline.TotalSeconds:0} s.");
        }
    }

    /// <summary>
    /// Proves something because an object's owner can only be set to an account its creator is, or by an administrator, who could
    /// read the history anyway.
    /// </summary>
    public static void VerifyServerOwner(PipeStream pipe)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        System.Security.Principal.IdentityReference? owner;
        try
        {
            owner = pipe.GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier));
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException or IOException)
        {
            // A server that does not even let us read its owner (our own DACL grants ReadPermissions) is not ours.
            throw new CliPipeOwnerException("Could not read the owner of the BetterClipboard pipe; refusing to use it.", ex);
        }

        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        if (owner is null || !owner.Equals(identity.User))
        {
            throw new CliPipeOwnerException();
        }
    }

    /// <summary>The wait asked for and some more; otherwise long enough for anything but an app that hangs.</summary>
    private static TimeSpan ResponseTimeout(CliRequest request)
    {
        return request.Command == CliCommands.Wait
            ? TimeSpan.FromSeconds(Math.Clamp(request.TimeoutSeconds ?? 60, 1, 3600) + 30)
            : TimeSpan.FromMinutes(2);
    }
}
