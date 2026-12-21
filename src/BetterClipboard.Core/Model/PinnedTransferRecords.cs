namespace BetterClipboard.Core.Model;

public sealed record PinnedGroupRecord(string Name, string Glyph);

public sealed record PinnedClipRecord(
    ClipKind Kind,
    string Preview,
    string SearchText,
    string ContentHash,
    DateTimeOffset CreatedUtc,
    DateTimeOffset LastUsedUtc,
    int UseCount,
    DateTimeOffset PinnedUtc,
    ClipOrigin Origin,
    string? SourceAppName,
    string? SourceAppPath,
    int? ImageWidth,
    int? ImageHeight,
    byte[]? Thumbnail,
    int PathCount,
    string? SourceTitle,
    CardTitle? Title,
    IReadOnlyList<ClipFormatData> Formats,
    IReadOnlyList<string> GroupNames);

public sealed record PinnedExport(IReadOnlyList<PinnedGroupRecord> Groups, IReadOnlyList<PinnedClipRecord> Clips);

public sealed record PinnedImportResult(int Added, int Skipped, int GroupsCreated, int Updated = 0);
