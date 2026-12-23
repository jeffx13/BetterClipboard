using System.Runtime.InteropServices.WindowsRuntime;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace BetterClipboard.Windows.Imaging;

public static class ImageCodec
{
    private const long MaxPixelsForPixelHash = 40_000_000;

    /// <summary>The hash is of the pixels, so that the same picture in another format is recognized.</summary>
    public static async Task<ImageAnalysis> AnalyzeAsync(byte[] encoded, uint maxThumbnailWidth, uint maxThumbnailHeight, CancellationToken cancellationToken)
    {
        using var input = await ToStreamAsync(encoded).ConfigureAwait(false);
        var decoder = await BitmapDecoder.CreateAsync(input).AsTask(cancellationToken).ConfigureAwait(false);
        uint width = decoder.PixelWidth;
        uint height = decoder.PixelHeight;

        string? pixelHash = (long)width * height > MaxPixelsForPixelHash
            ? null
            : ContentHasher.ForImagePixels((int)width, (int)height, await ReadPixelsAsync(decoder, cancellationToken).ConfigureAwait(false));

        double scale = Math.Min(1.0, Math.Min((double)maxThumbnailWidth / width, (double)maxThumbnailHeight / height));
        uint thumbWidth = Math.Max(1, (uint)Math.Round(width * scale));
        uint thumbHeight = Math.Max(1, (uint)Math.Round(height * scale));

        var transform = new BitmapTransform
        {
            ScaledWidth = thumbWidth,
            ScaledHeight = thumbHeight,
            // Fant = high-quality downscaling (area averaging); the default nearest-neighbor would alias text in screenshots.
            InterpolationMode = BitmapInterpolationMode.Fant,
        };
        var pixels = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb)
            .AsTask(cancellationToken).ConfigureAwait(false);

        var png = await EncodePngAsync(pixels.DetachPixelData(), thumbWidth, thumbHeight, BitmapAlphaMode.Premultiplied, cancellationToken).ConfigureAwait(false);
        return new ImageAnalysis((int)width, (int)height, png, pixelHash);
    }

    public static async Task<IReadOnlyList<ClipFormatData>> ToClipboardFormatsAsync(byte[] encoded, CancellationToken cancellationToken)
    {
        using var input = await ToStreamAsync(encoded).ConfigureAwait(false);
        var decoder = await BitmapDecoder.CreateAsync(input).AsTask(cancellationToken).ConfigureAwait(false);
        var pixels = await ReadPixelsAsync(decoder, cancellationToken).ConfigureAwait(false);
        var png = IsPng(encoded) ? encoded : await EncodePngAsync(pixels, decoder.PixelWidth, decoder.PixelHeight, BitmapAlphaMode.Straight, cancellationToken).ConfigureAwait(false);
        var dib = DibImage.CreateDibV5(pixels, (int)decoder.PixelWidth, (int)decoder.PixelHeight);
        return [new ClipFormatData(ClipFormatNames.Png, png), new ClipFormatData(ClipFormatNames.DibV5, dib)];
    }

    /// <returns>A PNG comes back as it is.</returns>
    public static async Task<byte[]> ToPngAsync(byte[] encoded, CancellationToken cancellationToken)
    {
        if (IsPng(encoded))
        {
            return encoded;
        }

        using var input = await ToStreamAsync(encoded).ConfigureAwait(false);
        var decoder = await BitmapDecoder.CreateAsync(input).AsTask(cancellationToken).ConfigureAwait(false);
        var pixels = await ReadPixelsAsync(decoder, cancellationToken).ConfigureAwait(false);
        return await EncodePngAsync(pixels, decoder.PixelWidth, decoder.PixelHeight, BitmapAlphaMode.Straight, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>More than one is an animation.</summary>
    public static async Task<uint> GetFrameCountAsync(byte[] encoded, CancellationToken cancellationToken)
    {
        using var input = await ToStreamAsync(encoded).ConfigureAwait(false);
        var decoder = await BitmapDecoder.CreateAsync(input).AsTask(cancellationToken).ConfigureAwait(false);
        return decoder.FrameCount;
    }

    /// <summary>Whether what a see-through picture shows is dark, so that it needs a light ground; null for a picture without see-through parts.</summary>
    public static async Task<bool?> IsDarkOnNothingAsync(byte[] encoded, CancellationToken cancellationToken)
    {
        using var input = await ToStreamAsync(encoded).ConfigureAwait(false);
        var decoder = await BitmapDecoder.CreateAsync(input).AsTask(cancellationToken).ConfigureAwait(false);
        if (decoder.BitmapAlphaMode == BitmapAlphaMode.Ignore)
        {
            return null;
        }

        var bgra = await ReadPixelsAsync(decoder, cancellationToken).ConfigureAwait(false);
        const int FewPercent = 5;
        long clear = 0;
        double light = 0;
        double solid = 0;
        for (int i = 0; i < bgra.Length; i += 4)
        {
            clear += bgra[i + 3] < 128 ? 1 : 0;
            solid += bgra[i + 3];
            light += ((0.07 * bgra[i]) + (0.72 * bgra[i + 1]) + (0.21 * bgra[i + 2])) * bgra[i + 3];
        }

        // The rounded corners of a window are see-through, too, and need no ground.
        return solid == 0 || clear * 100 < bgra.Length / 4 * FewPercent ? null : light / solid < 128;
    }

    private static bool IsPng(byte[] encoded) => encoded.AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G']);

    /// <summary>In one color space and without the transparency worked in, so that a picture has the same pixels from every format.</summary>
    private static async Task<byte[]> ReadPixelsAsync(BitmapDecoder decoder, CancellationToken cancellationToken)
    {
        var pixels = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.ColorManageToSRgb)
            .AsTask(cancellationToken).ConfigureAwait(false);
        return pixels.DetachPixelData();
    }

    private static async Task<byte[]> EncodePngAsync(byte[] bgra, uint width, uint height, BitmapAlphaMode alphaMode, CancellationToken cancellationToken)
    {
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output).AsTask(cancellationToken).ConfigureAwait(false);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, alphaMode, width, height, 96, 96, bgra);
        await encoder.FlushAsync().AsTask(cancellationToken).ConfigureAwait(false);
        output.Seek(0);
        // Use the buffer ReadAsync returns: WinRT may hand back a different IBuffer than the one passed in.
        var buffer = await output.ReadAsync(new global::Windows.Storage.Streams.Buffer((uint)output.Size), (uint)output.Size, InputStreamOptions.None)
            .AsTask(cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    private static async Task<InMemoryRandomAccessStream> ToStreamAsync(byte[] bytes)
    {
        var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(bytes.AsBuffer()).AsTask().ConfigureAwait(false);
        stream.Seek(0);
        return stream;
    }
}
