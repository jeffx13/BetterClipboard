using System.Text;

namespace BetterClipboard.Core.Content;

/// <summary>The bytes decide, not the name: a .png can hold a JPEG.</summary>
public static class ImageFileFormat
{
    private static ReadOnlySpan<byte> Png => [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];

    public static string? Detect(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith(Png))
        {
            return "PNG";
        }

        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return "JPEG";
        }

        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8))
        {
            return "GIF";
        }

        // TIFF in either byte order; JPEG XR (HD Photo) shares Intel byte order's "II" with its own version byte 0xBC.
        if (header.StartsWith("II*\0"u8) || header.StartsWith("MM\0*"u8))
        {
            return "TIFF";
        }

        if (header.Length >= 3 && header[0] == (byte)'I' && header[1] == (byte)'I' && header[2] == 0xBC)
        {
            return "JPEG XR";
        }

        if (header.Length >= 12 && header.StartsWith("RIFF"u8) && header[8..12].SequenceEqual("WEBP"u8))
        {
            return "WebP";
        }

        // ISO base media files: a size, then "ftyp", then the major brand that says which image codec they carry.
        if (header.Length >= 12 && header[4..8].SequenceEqual("ftyp"u8))
        {
            var brand = Encoding.ASCII.GetString(header[8..12]);
            if (brand is "avif" or "avis")
            {
                return "AVIF";
            }

            if (brand is "heic" or "heix" or "hevc" or "hevx" or "heim" or "heis" or "mif1" or "msf1")
            {
                return "HEIF";
            }

            return null;
        }

        // "BM" alone matches too much text to trust; a BMP file header's reserved words (bytes 6–9) are zero.
        if (header.Length >= 10 && header[0] == (byte)'B' && header[1] == (byte)'M' && header[6..10].IndexOfAnyExcept((byte)0) < 0)
        {
            return "BMP";
        }

        // An icon directory: reserved 0, type 1, at least one image.
        if (header.Length >= 6 && header[0] == 0 && header[1] == 0 && header[2] == 1 && header[3] == 0 && (header[4] | header[5]) != 0)
        {
            return "ICO";
        }

        return null;
    }
}
