using System.Buffers;
using System.Security.Cryptography;
using System.Text;

namespace BetterClipboard.Core.Content;

/// <summary>
/// What "Forget forever" recognizes a copy by. Line ends and surrounding spaces do not count: the same secret arrives with and
/// without them.
/// </summary>
public static class ForgetFingerprint
{
    /// <summary>What .NET's <c>Trim</c> removes, for the SQL that has to agree with it.</summary>
    public static readonly string WhitespaceCharacters =
        new(Enumerable.Range(0, char.MaxValue + 1).Select(i => (char)i).Where(char.IsWhiteSpace).ToArray());

    private const int ChunkChars = 16 * 1024;

    public static string Of(ClassifiedClip clip) => Of(clip.PlainText, clip.ContentHash);

    /// <param name="plainText">Null for files, pictures and formatted content without text.</param>
    public static string Of(string? plainText, string contentHash)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentHash);
        return plainText is { Length: > 0 } && ForText(plainText) is { } textFingerprint ? textFingerprint : contentHash;
    }

    /// <returns>Null for an empty text: its exact content counts then.</returns>
    public static string? ForText(string text)
    {
        var normalized = Normalize(text, out _);
        return normalized.IsEmpty ? null : HashNormalized(normalized);
    }

    public static string NormalizeText(string text) => Normalize(text, out _).ToString();

    private static ReadOnlySpan<char> Normalize(string text, out string? unified)
    {
        unified = null;
        if (text.Contains('\r'))
        {
            // Order matters: CRLF first, or "\r\n" would become two newlines.
            unified = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        }

        return (unified ?? text).AsSpan().Trim();
    }

    /// <summary>In pieces, so that a copy of 50 MB does not become one buffer of 150 MB.</summary>
    private static string HashNormalized(ReadOnlySpan<char> normalized)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> prefix = [(byte)'N', (byte)'\n'];
        hash.AppendData(prefix);

        // Lone surrogates become U+FFFD exactly as Encoding.UTF8.GetBytes would encode them.
        var encoder = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false).GetEncoder();

        // GetMaxByteCount(n) already allows for a high surrogate left over from the previous chunk.
        byte[] buffer = ArrayPool<byte>.Shared.Rent(Encoding.UTF8.GetMaxByteCount(ChunkChars));
        try
        {
            while (!normalized.IsEmpty)
            {
                var chunk = normalized[..Math.Min(ChunkChars, normalized.Length)];
                normalized = normalized[chunk.Length..];
                encoder.Convert(chunk, buffer, flush: normalized.IsEmpty, out int charsUsed, out int bytesUsed, out _);
                if (charsUsed != chunk.Length)
                {
                    // A lost end would make a fingerprint that no later copy has.
                    throw new InvalidOperationException("The UTF-8 buffer was too small for a chunk of text.");
                }

                hash.AppendData(buffer, 0, bytesUsed);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }

        Span<byte> digest = stackalloc byte[32];
        hash.GetHashAndReset(digest);
        return Convert.ToHexStringLower(digest);
    }
}
