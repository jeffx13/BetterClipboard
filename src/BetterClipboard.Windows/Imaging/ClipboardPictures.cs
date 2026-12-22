using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Windows.Imaging;

/// <summary>The picture of an item: its size, hash and preview when it is stored, and the full one as PNG.</summary>
public sealed class ClipboardPictures : IImageAnalyzer, IImageExporter
{
    /// <summary>Enough for a card at 200 % scaling.</summary>
    private const uint PreviewWidth = 720, PreviewHeight = 400;

    public Task<ImageAnalysis?> AnalyzeAsync(ClipCapture capture, CancellationToken cancellationToken) =>
        ReadAsync(capture, file => ImageCodec.AnalyzeAsync(file, PreviewWidth, PreviewHeight, cancellationToken));

    public Task<byte[]?> ToPngAsync(IReadOnlyList<ClipFormatData> formats, CancellationToken cancellationToken) =>
        ReadAsync(new ClipCapture { Formats = formats }, file => ImageCodec.ToPngAsync(file, cancellationToken));

    /// <summary>Bitmaps come from any program: a broken one costs its picture and nothing else.</summary>
    private static async Task<T?> ReadAsync<T>(ClipCapture capture, Func<byte[], Task<T>> read)
        where T : class
    {
        if (ContentClassifier.FindPrimaryImage(capture) is not { } picture)
        {
            return null;
        }

        try
        {
            return await read(picture.Name is ClipFormatNames.Png or ClipFormatNames.PngMime ? picture.Data : DibImage.ToBmpFile(picture.Data)).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn($"Could not read {picture.Name} ({picture.Data.Length:N0} bytes): {ex.Message}");
            return null;
        }
    }
}
