using BetterClipboard.Core.Content;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Services;

/// <summary>What decides whether a copy is kept and how; read again for every copy.</summary>
public sealed record CaptureRules
{
    public bool IsPaused { get; init; }

    public bool CaptureImages { get; init; } = true;

    public bool CaptureFiles { get; init; } = true;

    public bool TrimCopiedText { get; init; }

    /// <summary>1 GB: SQLite takes no more in one row.</summary>
    public const long LargestItem = 999_000_000;

    public long MaxItemBytes { get; init; } = LargestItem;

    public IReadOnlySet<string> IgnoredProcessNames { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public RetentionPolicy Retention { get; init; } = RetentionPolicy.Unlimited;

    public static CaptureRules FromSettings(AppSettings settings)
    {
        var retention = RetentionPolicy.From(settings.RetentionDays, settings.MaxTotalSizeMB);
        return new CaptureRules
        {
            IsPaused = settings.IsCapturePaused,
            CaptureImages = settings.CaptureImages,
            CaptureFiles = settings.CaptureFiles,
            TrimCopiedText = settings.TrimCopiedText,

            IgnoredProcessNames = new HashSet<string>(
                settings.IgnoredApps.Select(NormalizeProcessName).Where(n => n.Length > 0),
                StringComparer.OrdinalIgnoreCase),
            Retention = retention,

            // What is larger than the whole history may be would not stay.
            MaxItemBytes = retention.MaxTotalBytes > 0 ? Math.Min(LargestItem, retention.MaxTotalBytes) : LargestItem,
        };
    }

    /// <summary>A picture copied in a browser comes with markup but no text: without pictures, nothing of it is left to keep.</summary>
    public bool Records(ClassifiedClip classified) => classified.Kind switch
    {
        ClipKind.Image => CaptureImages,
        ClipKind.Files => CaptureFiles,
        ClipKind.RichText => CaptureImages || classified.PlainText is not null,
        _ => true,
    };

    public bool IsIgnored(SourceAppInfo? source) =>
        source is not null && IgnoredProcessNames.Contains(NormalizeProcessName(source.ProcessName));

    /// <returns>Without folder and extension; empty for blank input.</returns>
    public static string NormalizeProcessName(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var name = Path.GetFileName(value.Trim());
        return name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    }
}
