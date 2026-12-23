namespace BetterClipboard.Core.Model;

public sealed class ClipCapture
{
    /// <summary>Privacy marker formats are never included.</summary>
    public required IReadOnlyList<ClipFormatData> Formats { get; init; }

    public DateTimeOffset CapturedAtUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>The application that produced the content, when known.</summary>
    public SourceAppInfo? Source { get; init; }

    /// <summary>Where the capture came from; controls duplicate-merge behavior (see <see cref="ClipOrigin"/>).</summary>
    public ClipOrigin Origin { get; init; } = ClipOrigin.Captured;

    public string? SourceTitle { get; init; }

    /// <summary>A newer file replaces an earlier one. Null keeps it, so a later copy of the same picture does not drop its path.</summary>
    public SourceFile? File { get; init; }

    public bool PlainTextOnly { get; init; }

    public uint? ClipboardSequence { get; init; }

    /// <summary>Only ever adds a pin: an import cannot unpin.</summary>
    public bool Pin { get; init; }

    /// <summary>The user asked to keep this very item, by a pin, a group or a title: a pause and what is not recorded do not count then.</summary>
    public bool IsKept { get; init; }

    /// <summary>Brought over from what Windows remembers of earlier times, not something that happens now.</summary>
    public bool IsImport => Origin is ClipOrigin.WindowsHistory or ClipOrigin.WindowsPinned or ClipOrigin.RunDialogHistory;

    public ClipCapture WithFormats(IReadOnlyList<ClipFormatData> formats) => new()
    {
        Formats = formats,
        CapturedAtUtc = CapturedAtUtc,
        Source = Source,
        Origin = Origin,
        SourceTitle = SourceTitle,
        File = File,
        Pin = Pin,
        IsKept = IsKept,
        PlainTextOnly = PlainTextOnly,
        ClipboardSequence = ClipboardSequence,
    };

    public ClipFormatData? Find(string name)
    {
        foreach (var format in Formats)
        {
            if (string.Equals(format.Name, name, StringComparison.Ordinal))
            {
                return format;
            }
        }

        return null;
    }

    /// <summary>Total payload size across all formats, in bytes (what the entry will cost on disk).</summary>
    public long TotalBytes
    {
        get
        {
            long total = 0;
            foreach (var format in Formats)
            {
                total += format.Data.LongLength;
            }

            return total;
        }
    }
}
