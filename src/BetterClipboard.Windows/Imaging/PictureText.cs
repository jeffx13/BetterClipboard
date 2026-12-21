using System.Runtime.InteropServices.WindowsRuntime;
using BetterClipboard.Core.Content;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace BetterClipboard.Windows.Imaging;

public static class PictureText
{
    private const string ChineseLanguage = "zh-Hans-CN";

    internal static OcrEngine? CreateChineseEngine()
    {
        var chinese = new Language(ChineseLanguage);
        return OcrEngine.IsLanguageSupported(chinese) ? OcrEngine.TryCreateFromLanguage(chinese) : null;
    }

    internal static OcrEngine? CreateLatinEngine()
    {
        if (OcrEngine.TryCreateFromUserProfileLanguages() is { } profile)
        {
            return profile;
        }

        var english = new Language("en-US");
        return OcrEngine.IsLanguageSupported(english) ? OcrEngine.TryCreateFromLanguage(english) : null;
    }

    public static async Task<string> RecognizeAsync(byte[] encoded, CancellationToken cancellationToken = default)
    {
        var chineseEngine = CreateChineseEngine();
        var latinEngine = CreateLatinEngine();
        if (chineseEngine is null && latinEngine is null)
        {
            throw new NotSupportedException("Windows has no text recognition language installed for this user.");
        }

        using var input = new InMemoryRandomAccessStream();
        await input.WriteAsync(encoded.AsBuffer()).AsTask(cancellationToken).ConfigureAwait(false);
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input).AsTask(cancellationToken).ConfigureAwait(false);

        var transform = new BitmapTransform();
        uint largest = Math.Max(decoder.PixelWidth, decoder.PixelHeight);
        if (largest > OcrEngine.MaxImageDimension)
        {
            double scale = (double)OcrEngine.MaxImageDimension / largest;
            transform.ScaledWidth = Math.Max(1u, (uint)Math.Floor(decoder.PixelWidth * scale));
            transform.ScaledHeight = Math.Max(1u, (uint)Math.Floor(decoder.PixelHeight * scale));
        }

        using var bitmap = await decoder.GetSoftwareBitmapAsync(
            BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform, ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage)
            .AsTask(cancellationToken).ConfigureAwait(false);

        async Task<IReadOnlyList<OcrTextLine>> ReadAsync(OcrEngine? engine)
        {
            if (engine is null)
            {
                return [];
            }

            var result = await engine.RecognizeAsync(bitmap).AsTask(cancellationToken).ConfigureAwait(false);
            return result.Lines.Select(ToLine).ToList();
        }

        var chinese = await ReadAsync(chineseEngine).ConfigureAwait(false);
        return OcrLineMerge.Merge(chinese, await ReadAsync(latinEngine).ConfigureAwait(false));
    }

    private static OcrTextLine ToLine(OcrLine line)
    {
        var boxes = line.Words.Select(word => word.BoundingRect).ToList();
        return boxes.Count == 0
            ? new OcrTextLine(line.Text, 0, 0, 0, 0)
            : new OcrTextLine(line.Text, boxes.Min(b => b.Left), boxes.Min(b => b.Top), boxes.Max(b => b.Right), boxes.Max(b => b.Bottom));
    }
}
