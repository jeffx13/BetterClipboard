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

    public long MaxItemBytes { get; init; } = 64L * 1024 * 1024;

    public IReadOnlySet<string> IgnoredProcessNames { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    public RetentionPolicy Retention { get; init; } = RetentionPolicy.Unlimited;

    public static CaptureRules FromSettings(AppSettings settings)
    {
        return new CaptureRules
        {
            IsPaused = settings.IsCapturePaused,
            CaptureImages = settings.CaptureImages,
            CaptureFiles = settings.CaptureFiles,
            TrimCopiedText = settings.TrimCopiedText,

            IgnoredProcessNames = new HashSet<string>(
                settings.IgnoredApps.Select(NormalizeProcessName).Where(n => n.Length > 0),
                StringComparer.OrdinalIgnoreCase),
            Retention = RetentionPolicy.From(settings.RetentionDays, settings.MaxTotalSizeMB),
        };
    }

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
