namespace BetterClipboard.Core.Model;

/// <summary>An item leaving its last group starts its time limit anew, so that an old one is not removed the moment it leaves.</summary>
public sealed record ClipGroup(long Id, string Name, string Glyph, long ItemCount)
{
    /// <summary>Longer names are refused, not cut.</summary>
    public const int MaxNameLength = 40;

    /// <summary>One character of the symbol font: anything else would show as a box or overflow the button.</summary>
    public static bool IsValidGlyph(string? glyph) => glyph is { Length: 1 } && glyph[0] is >= '\uE000' and <= '\uF8FF';
}
