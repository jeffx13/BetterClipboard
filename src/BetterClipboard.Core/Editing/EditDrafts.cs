using System.Globalization;
using System.Text.Json;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Shells;

namespace BetterClipboard.Core.Editing;

/// <summary>An edit that was closed without saving. Edit on the same item brings it back.</summary>
/// <param name="BaseHash">The text the edit started from.</param>
public sealed record EditDraft(string Key, string Text, string BaseHash, DateTimeOffset SavedUtc, int? Caret = null);

public static class EditDrafts
{
    public const string StateName = "edit.drafts";

    public static string EntryKey(long entryId) => string.Create(CultureInfo.InvariantCulture, $"e:{entryId}");

    // By content for the items of other programs' lists: they get new ids each time they are read.
    public static string PromptKey(PromptAgent agent, string textHash) => $"p:{(int)agent}:{textHash}";

    public static string CommandKey(ShellKind shell, string contentHash) => $"s:{(int)shell}:{contentHash}";

    public static string PickKey(string filesHash) => $"f:{filesHash}";

    public static bool TryGetEntryId(string key, out long entryId)
    {
        entryId = 0;
        return key.StartsWith("e:", StringComparison.Ordinal) && long.TryParse(key.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out entryId);
    }

    public static string Format(IEnumerable<EditDraft> drafts) => JsonSerializer.Serialize(
        new Kept([.. drafts.Select(d => new KeptDraft(d.Key, d.Text, d.BaseHash, d.SavedUtc.UtcTicks, d.Caret))]), JsonSerializerOptions.Web);

    public static IReadOnlyList<EditDraft> Parse(string? value)
    {
        try
        {
            return string.IsNullOrEmpty(value) || JsonSerializer.Deserialize<Kept>(value, JsonSerializerOptions.Web) is not { Drafts: { } drafts }
                ? []
                : [.. drafts.Select(d => new EditDraft(d.Key, d.Text, d.Base ?? string.Empty, new DateTimeOffset(d.Saved, TimeSpan.Zero), d.Caret))];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private sealed record Kept(IReadOnlyList<KeptDraft> Drafts);

    private sealed record KeptDraft(string Key, string Text, string? Base, long Saved, int? Caret);
}
