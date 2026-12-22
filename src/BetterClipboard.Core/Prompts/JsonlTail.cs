using System.Buffers;
using System.Security.Cryptography;

namespace BetterClipboard.Core.Prompts;

public readonly record struct TailFileState(long Length, DateTimeOffset LastWriteUtc, string? FileId);

/// <summary>
/// How far a file was read, with hashes of its beginning and of the bytes before that place: enough to tell "only appended" from
/// "rewritten" without a copy of the file.
/// </summary>
public sealed record TailCheckpoint
{
    public long Offset { get; init; }

    public long Length { get; init; }

    public DateTimeOffset LastWriteUtc { get; init; }

    public string? FileId { get; init; }

    public string HeadHash { get; init; } = string.Empty;

    public string AnchorHash { get; init; } = string.Empty;

    public DateTimeOffset? HighWaterUtc { get; init; }

    public int Rewrites { get; init; }
}

public enum TailChange
{
    First,

    Unchanged,

    Appended,

    Truncated,

    Rewritten,

    Replaced,
}

public sealed record TailReadResult(TailChange Change, TailCheckpoint Checkpoint, long BytesRead, int Lines)
{
    public bool IsReset => Change is TailChange.Truncated or TailChange.Rewritten or TailChange.Replaced;
}

public delegate void TailLineHandler(ReadOnlySpan<byte> line);

/// <summary>Reads only the lines added to a file since the last time, or all of it when it was rewritten.</summary>
public static class JsonlTail
{
    private const int HeadBytes = 4096;

    private const int AnchorBytes = 4096;

    /// <summary>Longer lines are skipped: no prompt comes near it, only a tool's output does.</summary>
    private const int MaxLineBytes = 64 * 1024 * 1024;

    public const int ChunkBytes = 256 * 1024;

    public static TailReadResult Read(Stream stream, TailFileState state, TailCheckpoint? checkpoint, TailLineHandler onLine, CancellationToken cancellationToken = default) =>
        Read(stream, state, checkpoint, onLine, MaxLineBytes, cancellationToken);

    internal static TailReadResult Read(Stream stream, TailFileState state, TailCheckpoint? checkpoint, TailLineHandler onLine, int maxLineBytes, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxLineBytes);
        if (!stream.CanRead)
        {
            throw new ArgumentException("The stream must be readable.", nameof(stream));
        }

        if (!stream.CanSeek)
        {
            return ReadUnseekable(stream, state, checkpoint, onLine, maxLineBytes, cancellationToken);
        }

        long length = state.Length;
        var change = checkpoint is null ? TailChange.First : Classify(stream, length, state.FileId, checkpoint);
        long start = change is TailChange.Unchanged or TailChange.Appended ? checkpoint!.Offset : 0;
        long consumed = start;
        long bytesRead = 0;
        int lines = 0;
        if (length > start)
        {
            stream.Seek(start, SeekOrigin.Begin);
            (consumed, bytesRead, lines) = ReadLines(stream, start, length, onLine, maxLineBytes, cancellationToken);
        }

        // Without a new complete line nothing is new.
        if (change == TailChange.Appended && lines == 0)
        {
            change = TailChange.Unchanged;
        }

        // Nothing consumed past the verified checkpoint: its fingerprints still hold, no need to read them again.
        bool sameOffset = checkpoint is not null && change == TailChange.Unchanged && consumed == checkpoint.Offset;
        var next = new TailCheckpoint
        {
            Offset = consumed,
            Length = length,
            LastWriteUtc = state.LastWriteUtc,
            FileId = state.FileId,
            HeadHash = sameOffset ? checkpoint!.HeadHash : HashRange(stream, 0, Math.Min(HeadBytes, consumed)),
            AnchorHash = sameOffset ? checkpoint!.AnchorHash : HashRange(stream, Math.Max(0, consumed - AnchorBytes), consumed),
            HighWaterUtc = checkpoint?.HighWaterUtc,
            Rewrites = (checkpoint?.Rewrites ?? 0) + (change is TailChange.Truncated or TailChange.Rewritten or TailChange.Replaced ? 1 : 0),
        };
        return new TailReadResult(change, next, bytesRead, lines);
    }

    private static TailChange Classify(Stream stream, long length, string? fileId, TailCheckpoint checkpoint)
    {
        // An unknown id on either side proves nothing; only two known, different ids prove a replacement.
        if (fileId is not null && checkpoint.FileId is not null && !string.Equals(fileId, checkpoint.FileId, StringComparison.Ordinal))
        {
            return TailChange.Replaced;
        }

        if (length < checkpoint.Offset)
        {
            return TailChange.Truncated;
        }

        if (checkpoint.Offset == 0)
        {
            // Nothing was consumed (empty file, or one partial line): there is nothing to verify.
            return TailChange.Appended;
        }

        // The end first: that is what changes when lines before it are dropped.
        if (!string.Equals(HashRange(stream, Math.Max(0, checkpoint.Offset - AnchorBytes), checkpoint.Offset), checkpoint.AnchorHash, StringComparison.Ordinal)
            || !string.Equals(HashRange(stream, 0, Math.Min(HeadBytes, checkpoint.Offset)), checkpoint.HeadHash, StringComparison.Ordinal))
        {
            return TailChange.Rewritten;
        }

        return TailChange.Appended;
    }

    /// <summary>A packed file cannot be read from the middle: from the start, unless nothing changed.</summary>
    private static TailReadResult ReadUnseekable(Stream stream, TailFileState state, TailCheckpoint? checkpoint, TailLineHandler onLine, int maxLineBytes, CancellationToken cancellationToken)
    {
        if (checkpoint is not null && checkpoint.Length == state.Length && checkpoint.LastWriteUtc == state.LastWriteUtc
            && string.Equals(checkpoint.FileId, state.FileId, StringComparison.Ordinal))
        {
            return new TailReadResult(TailChange.Unchanged, checkpoint, 0, 0);
        }

        var (consumed, bytesRead, lines) = ReadLines(stream, 0, long.MaxValue, onLine, maxLineBytes, cancellationToken);
        var change = checkpoint is null ? TailChange.First : TailChange.Rewritten;
        var next = new TailCheckpoint
        {
            // The offset is in decompressed bytes; it is never seeked to, only kept for diagnostics.
            Offset = consumed,
            Length = state.Length,
            LastWriteUtc = state.LastWriteUtc,
            FileId = state.FileId,
            HighWaterUtc = checkpoint?.HighWaterUtc,
            Rewrites = (checkpoint?.Rewrites ?? 0) + (checkpoint is null ? 0 : 1),
        };
        return new TailReadResult(change, next, bytesRead, lines);
    }

    private static (long Consumed, long BytesRead, int Lines) ReadLines(Stream stream, long start, long end, TailLineHandler onLine, int maxLineBytes, CancellationToken cancellationToken)
    {
        var chunk = ArrayPool<byte>.Shared.Rent(ChunkBytes);

        // A line that does not fit in the rest of a chunk is assembled here (grown as needed, up to MaxLineBytes).
        byte[]? carry = null;
        int carryLength = 0;
        bool skippingLongLine = false;
        long position = start;
        long consumed = start;
        long bytesRead = 0;
        int lines = 0;
        try
        {
            while (position < end)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int want = (int)Math.Min(chunk.Length, end - position);
                int read = stream.Read(chunk, 0, want);
                if (read <= 0)
                {
                    // Cut shorter while it was read; the next time shows whether it was rewritten.
                    break;
                }

                bytesRead += read;
                position += read;
                var data = chunk.AsSpan(0, read);
                int lineStart = 0;
                while (true)
                {
                    int newline = data[lineStart..].IndexOf((byte)'\n');
                    if (newline < 0)
                    {
                        // The rest of this chunk is the start (or middle) of a line that ends in a later chunk.
                        AppendCarry(ref carry, ref carryLength, ref skippingLongLine, data[lineStart..], maxLineBytes);
                        break;
                    }

                    var piece = data.Slice(lineStart, newline);
                    lineStart += newline + 1;
                    consumed = position - read + lineStart;
                    lines++;
                    if (skippingLongLine)
                    {
                        skippingLongLine = false;
                        carryLength = 0;
                        continue;
                    }

                    if (carryLength > 0)
                    {
                        AppendCarry(ref carry, ref carryLength, ref skippingLongLine, piece, maxLineBytes);
                        if (skippingLongLine)
                        {
                            skippingLongLine = false;
                            carryLength = 0;
                            continue;
                        }

                        Deliver(carry.AsSpan(0, carryLength), onLine);
                        carryLength = 0;
                    }
                    else if (piece.Length > maxLineBytes)
                    {
                        // Whole within one chunk, but over the limit (only a limit below the chunk size can see this).
                        continue;
                    }
                    else
                    {
                        Deliver(piece, onLine);
                    }
                }
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(chunk);
            if (carry is not null)
            {
                ArrayPool<byte>.Shared.Return(carry);
            }
        }

        return (consumed, bytesRead, lines);
    }

    private static void Deliver(ReadOnlySpan<byte> line, TailLineHandler onLine) =>
        onLine(line.Length > 0 && line[^1] == (byte)'\r' ? line[..^1] : line);

    private static void AppendCarry(ref byte[]? carry, ref int carryLength, ref bool skipping, ReadOnlySpan<byte> part, int maxLineBytes)
    {
        if (skipping || part.IsEmpty)
        {
            return;
        }

        if ((long)carryLength + part.Length > maxLineBytes)
        {
            skipping = true;
            carryLength = 0;
            return;
        }

        if (carry is null || carry.Length < carryLength + part.Length)
        {
            var bigger = ArrayPool<byte>.Shared.Rent(Math.Max(carryLength + part.Length, carry is null ? 4096 : carry.Length * 2));
            if (carry is not null)
            {
                carry.AsSpan(0, carryLength).CopyTo(bigger);
                ArrayPool<byte>.Shared.Return(carry);
            }

            carry = bigger;
        }

        part.CopyTo(carry.AsSpan(carryLength));
        carryLength += part.Length;
    }

    /// <returns>Empty when there is less than asked for.</returns>
    private static string HashRange(Stream stream, long from, long to)
    {
        int count = (int)Math.Max(0, to - from);
        if (count == 0)
        {
            return string.Empty;
        }

        var buffer = ArrayPool<byte>.Shared.Rent(count);
        try
        {
            stream.Seek(from, SeekOrigin.Begin);
            int total = stream.ReadAtLeast(buffer.AsSpan(0, count), count, throwOnEndOfStream: false);
            if (total < count)
            {
                // A value no checkpoint has, so the next look finds the file changed.
                return "short";
            }

            Span<byte> digest = stackalloc byte[SHA256.HashSizeInBytes];
            SHA256.HashData(buffer.AsSpan(0, count), digest);
            return Convert.ToHexStringLower(digest[..16]);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
