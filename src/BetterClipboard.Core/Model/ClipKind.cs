namespace BetterClipboard.Core.Model;

/// <summary>Stored as numbers: append only, never renumber.</summary>
public enum ClipKind
{
    /// <summary>Plain text without richer formats.</summary>
    Text = 0,

    /// <summary>Text that also carries HTML and/or RTF (e.g. copied from a browser or Word).</summary>
    RichText = 1,

    /// <summary>A single absolute http/https/ftp/mailto URL (or a bare <c>www.</c> host).</summary>
    Link = 2,

    /// <summary>A single color literal such as <c>#1E90FF</c> or <c>rgb(30, 144, 255)</c>.</summary>
    Color = 3,

    /// <summary>A bitmap (DIB/DIBV5/PNG) without accompanying text.</summary>
    Image = 4,

    Files = 5,
}
