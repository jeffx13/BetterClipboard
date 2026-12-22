using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Cli;

public interface IClipboardWriter
{
    Task WriteAsync(IReadOnlyList<ClipFormatData> formats);
}

public interface IImageExporter
{
    Task<byte[]?> ToPngAsync(IReadOnlyList<ClipFormatData> formats, CancellationToken cancellationToken);
}
