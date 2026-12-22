using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Content;

public sealed record ImageAnalysis(int Width, int Height, byte[]? ThumbnailPng, string? PixelHash = null);

public interface IImageAnalyzer
{
    /// <summary>Called on the history's worker thread. Null when nothing could be decoded: a broken picture must not stop the recording.</summary>
    Task<ImageAnalysis?> AnalyzeAsync(ClipCapture capture, CancellationToken cancellationToken);
}
