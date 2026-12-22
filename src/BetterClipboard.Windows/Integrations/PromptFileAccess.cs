using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Windows.Interop;
using ZstdSharp;

namespace BetterClipboard.Windows.Integrations;

/// <summary>
/// Opens the agents' files so that they notice nothing. While Codex writes a line it locks the file, for microseconds, so reading
/// is tried again. Size and time come from the open file, because the folder still shows the old ones of a file that is being
/// written.
/// </summary>
internal static class PromptFileAccess
{
    private const int LockRetries = 20;

    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(25);

    private const int MaxFirstLineBytes = 16 * 1024 * 1024;

    private const long MaxPasteBytes = 64L * 1024 * 1024;

    private const int SharingViolation = unchecked((int)0x80070020);

    private const int LockViolation = unchecked((int)0x80070021);

    public static T WithLockRetries<T>(Func<T> read, CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                return read();
            }
            catch (IOException ex) when (IsLockConflict(ex) && attempt < LockRetries)
            {
                // Codex's history write holds its lock for microseconds; anything longer is someone else, still harmless.
                cancellationToken.WaitHandle.WaitOne(LockRetryDelay);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    private static bool IsLockConflict(IOException exception) => exception.HResult is SharingViolation or LockViolation;

    public static FileStream OpenShared(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, FileOptions.SequentialScan);

    /// <returns>Without an id when Windows does not tell it.</returns>
    public static TailFileState StateOf(FileStream stream)
    {
        long length = stream.Length;
        if (NativeMethods.GetFileInformationByHandle(stream.SafeFileHandle, out var info))
        {
            long write = ((long)info.ftLastWriteTimeHigh << 32) | info.ftLastWriteTimeLow;
            var id = string.Create(CultureInfo.InvariantCulture, $"{info.dwVolumeSerialNumber:x8}-{info.nFileIndexHigh:x8}{info.nFileIndexLow:x8}");
            return new TailFileState(length, DateTimeOffset.FromFileTime(write).ToUniversalTime(), id);
        }

        // Read the error at once (before any other call); the state is still usable without an identity.
        _ = Marshal.GetLastPInvokeError();
        return new TailFileState(length, File.GetLastWriteTimeUtc(stream.SafeFileHandle), null);
    }

    /// <summary>A packed session file cannot be read from the middle.</summary>
    public static Stream ContentOf(FileStream file, bool compressed) =>
        compressed ? new DecompressionStream(file, leaveOpen: true) : file;

    /// <returns>Without its line break.</returns>
    public static byte[] ReadFirstLine(Stream stream)
    {
        using var line = new MemoryStream();
        var buffer = new byte[64 * 1024];
        while (line.Length < MaxFirstLineBytes)
        {
            int read = stream.Read(buffer, 0, buffer.Length);
            if (read <= 0)
            {
                break;
            }

            int newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
            if (newline >= 0)
            {
                line.Write(buffer, 0, newline);
                break;
            }

            line.Write(buffer, 0, read);
        }

        var bytes = line.ToArray();
        return bytes.Length > 0 && bytes[^1] == (byte)'\r' ? bytes[..^1] : bytes;
    }

    /// <returns>Null when it is gone.</returns>
    public static string? ReadPaste(string configFolder, string contentHash)
    {
        if (ClaudeCodeHistory.PasteCachePath(configFolder, contentHash) is not { } path)
        {
            return null;
        }

        try
        {
            using var stream = OpenShared(path);
            if (stream.Length > MaxPasteBytes)
            {
                return null;
            }

            using var reader = new StreamReader(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Cleaned up by Claude Code (its cleanup period), or never written: keep the placeholder.
            return null;
        }
    }
}
