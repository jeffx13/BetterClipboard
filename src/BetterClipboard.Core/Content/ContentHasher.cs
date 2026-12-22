using System.Security.Cryptography;
using System.Text;

namespace BetterClipboard.Core.Content;

/// <summary>
/// Finds the item a copy equals. Only its main content counts, so the same sentence copied from a browser and from Notepad is one
/// item. Changing this ends that for everything stored before.
/// </summary>
public static class ContentHasher
{
    public static string ForText(string text) => Hash('T', Encoding.UTF8.GetBytes(text));

    public static string ForFiles(IReadOnlyList<string> paths) =>
        Hash('F', Encoding.UTF8.GetBytes(string.Join('\n', paths).ToUpperInvariant()));

    public static string ForImage(ReadOnlySpan<byte> imageBytes) => Hash('I', imageBytes);

    /// <summary>Top row first, BGRA with straight alpha. The size counts too: a 2 × 8 and an 8 × 2 picture can hold the same bytes.</summary>
    public static string ForImagePixels(int width, int height, ReadOnlySpan<byte> bgraPixels)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> header = stackalloc byte[10];
        header[0] = (byte)'P';
        header[1] = (byte)'\n';
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header[2..], width);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header[6..], height);
        hash.AppendData(header);
        hash.AppendData(bgraPixels);
        Span<byte> digest = stackalloc byte[32];
        hash.GetHashAndReset(digest);
        return Convert.ToHexStringLower(digest);
    }

    public static string ForRichOnly(ReadOnlySpan<byte> richBytes) => Hash('R', richBytes);

    private static string Hash(char domain, ReadOnlySpan<byte> payload)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> prefix = [(byte)domain, (byte)'\n'];
        hash.AppendData(prefix);
        hash.AppendData(payload);
        Span<byte> digest = stackalloc byte[32];
        hash.GetHashAndReset(digest);
        return Convert.ToHexStringLower(digest);
    }
}
