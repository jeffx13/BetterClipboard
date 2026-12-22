namespace BetterClipboard.Core.Model;

public sealed record ForgottenItem(
    long Id,
    ClipKind Kind,
    int? TextLength,
    int? FileCount,
    int? ImageWidth,
    int? ImageHeight,
    string? SourceAppName,
    DateTimeOffset ForgottenUtc,
    long BlockedCount,
    DateTimeOffset? LastBlockedUtc);

public sealed record ForgetResult(ForgottenItem Item, IReadOnlyList<long> RemovedIds);
