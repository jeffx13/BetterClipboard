using System.Globalization;
using System.Text.RegularExpressions;

namespace BetterClipboard.Core.Content;

/// <summary>Eight hex digits are read as XAML writes them, alpha first; CSS puts it last. That only matters for the color shown.</summary>
public static partial class ColorLiteral
{
    /// <summary>Whether a text means a color: "#404" and "#1234" are read as numbers, "#fa0" and "#333" are not.</summary>
    public static bool IsColor(string text) => TryParse(text, out _) && !NumberPattern().IsMatch(text.Trim());

    public static bool TryParse(string? text, out (byte A, byte R, byte G, byte B) color)
    {
        color = default;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 40)
        {
            return false;
        }

        var trimmed = text.Trim();
        var hex = HexPattern().Match(trimmed);
        if (hex.Success)
        {
            var digits = hex.Groups[1].Value;
            switch (digits.Length)
            {
                case 3:
                case 4:
                    // Short forms double each nibble: #1af == #11aaff. Four digits are CSS #RGBA.
                    byte r = Nibble(digits[0]), g = Nibble(digits[1]), b = Nibble(digits[2]);
                    byte a = digits.Length == 4 ? Nibble(digits[3]) : (byte)0xFF;
                    color = (a, r, g, b);
                    return true;
                case 6:
                    color = (0xFF, Byte(digits, 0), Byte(digits, 2), Byte(digits, 4));
                    return true;
                case 8:
                    color = (Byte(digits, 0), Byte(digits, 2), Byte(digits, 4), Byte(digits, 6));
                    return true;
            }

            return false;
        }

        var rgb = RgbPattern().Match(trimmed);
        if (!rgb.Success)
        {
            return false;
        }

        if (!TryChannel(rgb.Groups[1].Value, out var red) ||
            !TryChannel(rgb.Groups[2].Value, out var green) ||
            !TryChannel(rgb.Groups[3].Value, out var blue))
        {
            return false;
        }

        byte alpha = 0xFF;
        if (rgb.Groups[4].Success)
        {
            if (!double.TryParse(rgb.Groups[4].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var alphaValue) ||
                alphaValue is < 0 or > 1)
            {
                return false;
            }

            alpha = (byte)Math.Round(alphaValue * 255);
        }

        color = (alpha, red, green, blue);
        return true;
    }

    private static byte Nibble(char c)
    {
        int v = Convert.ToInt32(c.ToString(), 16);
        return (byte)((v << 4) | v);
    }

    private static byte Byte(string digits, int index) =>
        byte.Parse(digits.AsSpan(index, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);

    private static bool TryChannel(string value, out byte channel) =>
        byte.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out channel);

    [GeneratedRegex(@"^#([0-9a-fA-F]{3,4}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})$", RegexOptions.CultureInvariant)]
    private static partial Regex HexPattern();

    /// <summary>Three or four digits that are not all the same.</summary>
    [GeneratedRegex(@"^#(\d)(?!\1+$)\d{2,3}$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    [GeneratedRegex(@"^rgba?\(\s*(\d{1,3})\s*,\s*(\d{1,3})\s*,\s*(\d{1,3})\s*(?:,\s*(\d*\.?\d+)\s*)?\)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex RgbPattern();
}
