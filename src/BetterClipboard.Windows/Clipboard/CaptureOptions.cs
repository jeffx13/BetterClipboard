using BetterClipboard.Core.Services;

namespace BetterClipboard.Windows.Clipboard;

public sealed record CaptureOptions
{
    /// <summary>Copy app-private formats too (see <c>AppSettings.PreserveAllFormats</c>).</summary>
    public bool PreserveAllFormats { get; init; }

    /// <summary>Copy image formats (DIB/DIBV5/PNG).</summary>
    public bool CaptureImages { get; init; } = true;

    /// <summary>Copy file lists (<c>CF_HDROP</c> + <c>Preferred DropEffect</c>).</summary>
    public bool CaptureFiles { get; init; } = true;

    /// <summary>A larger format is left out before it is copied from the other program's memory.</summary>
    public long MaxItemBytes { get; init; } = CaptureRules.LargestItem;
}
