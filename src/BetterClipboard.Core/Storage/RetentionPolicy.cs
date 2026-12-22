namespace BetterClipboard.Core.Storage;

/// <summary>What the history lets go by itself. Pinned and grouped entries always stay.</summary>
/// <param name="MaxAge">Entries not used for longer go; null keeps them.</param>
/// <param name="MaxTotalBytes">Above this the oldest go, pictures and files first; 0 is no limit.</param>
public sealed record RetentionPolicy(TimeSpan? MaxAge, long MaxTotalBytes)
{
    public static RetentionPolicy Unlimited { get; } = new(null, 0);

    /// <summary>The limits as Settings holds them; 0 is no limit.</summary>
    public static RetentionPolicy From(int days, int megabytes) => new(days > 0 ? TimeSpan.FromDays(days) : null, megabytes * 1024L * 1024);
}
