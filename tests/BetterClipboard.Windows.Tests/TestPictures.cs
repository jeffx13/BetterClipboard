using System.Runtime.InteropServices.WindowsRuntime;
using BetterClipboard.Windows.Imaging;
using global::Windows.Graphics.Imaging;
using global::Windows.Storage.Streams;

namespace BetterClipboard.Windows.Tests;

/// <summary>Small pictures, one for each seed.</summary>
internal static class TestPictures
{
    public static Task<byte[]> PngAsync(int width, int height, byte seed) =>
        ImageCodec.ToPngAsync(DibImage.ToBmpFile(DibImage.CreateDibV5(Pixels(width, height, seed), width, height)), TestContext.Current.CancellationToken);

    /// <summary>A GIF of two frames, as a screen recorder saves it.</summary>
    public static async Task<byte[]> AnimatedGifAsync()
    {
        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.GifEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, 8, 8, 96, 96, Pixels(8, 8, 1));
        await encoder.GoToNextFrameAsync();
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, 8, 8, 96, 96, Pixels(8, 8, 200));
        await encoder.FlushAsync();
        stream.Seek(0);
        var buffer = await stream.ReadAsync(new global::Windows.Storage.Streams.Buffer((uint)stream.Size), (uint)stream.Size, InputStreamOptions.None);
        return buffer.ToArray();
    }

    /// <summary>Opaque BGRA pixels, top row first.</summary>
    public static byte[] Pixels(int width, int height, byte seed)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = (byte)(seed + i);
            pixels[i + 1] = seed;
            pixels[i + 2] = (byte)(i / 4);
            pixels[i + 3] = 255;
        }

        return pixels;
    }
}
