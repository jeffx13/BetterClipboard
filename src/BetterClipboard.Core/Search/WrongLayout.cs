namespace BetterClipboard.Core.Search;

/// <summary>
/// The search as it would read typed in the PC's other keyboard layouts: nobody knows which one it was typed in, so every layout
/// that can type it counts.
/// </summary>
public static class WrongLayout
{
    public const int MaxAlternates = 8;

    public const int MaxLength = 200;

    /// <returns>Without the search itself; empty when there is nothing to convert.</returns>
    public static IReadOnlyList<string> Alternates(string? text, IReadOnlyList<IKeyboardLayout> layouts)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength || layouts.Count < 2)
        {
            return [];
        }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal) { text };
        var keys = new LayoutKey[text.Length];
        foreach (var source in layouts)
        {
            if (!KeysOf(text, source, keys))
            {
                continue;
            }

            foreach (var target in layouts)
            {
                if (ReferenceEquals(target, source))
                {
                    continue;
                }

                var reading = Read(text, keys, target);
                if (seen.Add(reading))
                {
                    result.Add(reading);
                    if (result.Count == MaxAlternates)
                    {
                        return result;
                    }
                }
            }
        }

        return result;
    }

    private static bool KeysOf(string text, IKeyboardLayout layout, LayoutKey[] keys)
    {
        for (int i = 0; i < text.Length; i++)
        {
            if (layout.KeyOf(text[i]) is not { } key)
            {
                return false;
            }

            keys[i] = key;
        }

        return true;
    }

    private static string Read(string text, LayoutKey[] keys, IKeyboardLayout layout)
    {
        var builder = new System.Text.StringBuilder(text.Length);
        for (int i = 0; i < text.Length; i++)
        {
            builder.Append(layout.TextOf(keys[i]) is { Length: > 0 } typed ? typed : text[i].ToString());
        }

        return builder.ToString();
    }

    public interface IKeyboardLayout
    {
        /// <returns>Null when no key types it.</returns>
        LayoutKey? KeyOf(char c);

        /// <returns>Null when it types none, such as a dead key.</returns>
        string? TextOf(LayoutKey key);
    }
}

public readonly record struct LayoutKey(int VirtualKey, int Shift);
