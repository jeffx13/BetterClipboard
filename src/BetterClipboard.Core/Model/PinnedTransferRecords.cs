namespace BetterClipboard.Core.Model;

public sealed record PinnedGroupRecord(string Name, string Glyph);

/// <param name="PinnedUtc">Null for one that is only in a group.</param>
public sealed record PinnedClipRecord(
    ClipKind Kind,
    string Preview,
    string SearchText,
    string ContentHash,
    DateTimeOffset CreatedUtc,
    DateTimeOffset LastUsedUtc,
    int UseCount,
    DateTimeOffset? PinnedUtc,
    ClipOrigin Origin,
    string? SourceAppName,
    string? SourceAppPath,
    int? ImageWidth,
    int? ImageHeight,
    byte[]? Thumbnail,
    int PathCount,
    string? SourceTitle,
    string? Title,
    IReadOnlyList<ClipFormatData> Formats,
    IReadOnlyList<string> GroupNames);

public sealed record PinnedExport(IReadOnlyList<PinnedGroupRecord> Groups, IReadOnlyList<PinnedClipRecord> Clips);

/// <param name="Skipped">The history had them just so.</param>
/// <param name="Updated">The history had them, without the pin, a group or the title.</param>
/// <param name="Forgotten">The user had their content forgotten forever.</param>
public sealed record PinnedImportResult(int Added, int Skipped, int Updated = 0, int Forgotten = 0);
