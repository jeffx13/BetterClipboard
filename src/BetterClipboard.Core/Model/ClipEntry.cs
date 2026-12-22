namespace BetterClipboard.Core.Model;

public sealed class ClipEntry
{
    public long Id { get; init; }

    /// <summary>Presentation category decided at capture time.</summary>
    public ClipKind Kind { get; init; }

    public string Preview { get; init; } = string.Empty;

    /// <summary>SHA-256 (lowercase hex) of the primary content; the deduplication key.</summary>
    public string ContentHash { get; init; } = string.Empty;

    /// <summary>When the content was first seen (copy time for imports).</summary>
    public DateTimeOffset CreatedUtc { get; init; }

    /// <summary>When the content was last copied or pasted; the recency sort key.</summary>
    public DateTimeOffset LastUsedUtc { get; init; }

    /// <summary>How many times the content was copied/pasted (1 for a fresh entry).</summary>
    public int UseCount { get; init; }

    /// <summary>Pinned entries are exempt from every retention rule and survive "clear history".</summary>
    public bool IsPinned { get; init; }

    public IReadOnlyList<long> GroupIds { get; init; } = [];

    /// <summary>Whether the entry is in at least one group — and therefore kept like a pinned entry.</summary>
    public bool IsGrouped => GroupIds.Count > 0;

    /// <summary>Where the entry was first created from.</summary>
    public ClipOrigin Origin { get; init; }

    /// <summary>Friendly name of the source application, when known.</summary>
    public string? SourceAppName { get; init; }

    public string? SourceAppPath { get; init; }

    /// <summary>Total stored payload size in bytes across all formats.</summary>
    public long SizeBytes { get; init; }

    /// <summary>Stored format names in replay order (for badges such as HTML/RTF/PNG).</summary>
    public IReadOnlyList<string> FormatNames { get; init; } = [];

    public int? ImageWidth { get; init; }

    public int? ImageHeight { get; init; }

    /// <summary>Whether a PNG thumbnail exists (fetch it with <see cref="Storage.ClipStore.GetThumbnail"/>).</summary>
    public bool HasThumbnail { get; init; }

    /// <summary>Above 0 lists a text under Files too; it still pastes as text.</summary>
    public int PathCount { get; init; }

    /// <summary>Whether the entry's text is nothing but paths (<see cref="PathCount"/> above 0).</summary>
    public bool IsPathText => PathCount > 0;

    /// <summary>When the text was last run as a Win+R command.</summary>
    public DateTimeOffset? LastRunUtc { get; init; }

    /// <summary>Whether the entry was ever run as a Win+R command (<see cref="LastRunUtc"/> set): it can be run again.</summary>
    public bool HasRunHistory => LastRunUtc is not null;

    /// <summary>The document the text came from, such as the name of a Notepad++ tab.</summary>
    public string? SourceTitle { get; init; }

    /// <summary>When the program it came from last changed it in place. That does not move the item, so its caption shows this time.</summary>
    public DateTimeOffset? EditedUtc { get; init; }

    public SourceFile? File { get; init; }

    public string? Title { get; init; }

    public string? PictureText { get; init; }

    public double? SearchQuality { get; init; }

    /// <summary>Whether any rich text format (HTML/RTF) is stored, i.e. "paste as plain text" differs from paste.</summary>
    public bool HasRichFormats =>
        FormatNames.Contains(ClipFormatNames.Html) || FormatNames.Contains(ClipFormatNames.Rtf);
}
