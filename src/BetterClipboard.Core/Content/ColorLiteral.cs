using System.Globalization;
using System.Text.RegularExpressions;

namespace BetterClipboard.Core.Content;

/// <summary>Eight hex digits are read as XAML writes them, alpha first; CSS puts it last.</summary>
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
        if (rgb.Success)
        {
            if (!TryChannel(rgb.Groups[1].Value, out var red) ||
                !TryChannel(rgb.Groups[2].Value, out var green) ||
                !TryChannel(rgb.Groups[3].Value, out var blue) ||
                !TryAlpha(rgb.Groups[4], out byte alpha))
            {
                return false;
            }

            color = (alpha, red, green, blue);
            return true;
        }

        var hsl = HslPattern().Match(trimmed);
        if (!hsl.Success ||
            !TryNumber(hsl.Groups[1], 360, out double hue) ||
            !TryNumber(hsl.Groups[2], 100, out double saturation) ||
            !TryNumber(hsl.Groups[3], 100, out double lightness) ||
            !TryAlpha(hsl.Groups[4], out byte opacity))
        {
            return false;
        }

        color = FromHsl(opacity, hue, saturation / 100, lightness / 100);
        return true;
    }

    /// <summary>
    /// A color as CSS can write it. HEX leaves out how see-through the color is, because programs disagree on where that stands.
    /// </summary>
    public static IReadOnlyList<(string Name, string Text)> Notations((byte A, byte R, byte G, byte B) color)
    {
        string a = color.A == 0xFF ? string.Empty : "a", alpha = color.A == 0xFF ? string.Empty : ", " + Alpha(color.A);
        return
        [
            ("HEX", string.Create(CultureInfo.InvariantCulture, $"#{color.R:x2}{color.G:x2}{color.B:x2}")),
            ("RGB", string.Create(CultureInfo.InvariantCulture, $"rgb{a}({color.R}, {color.G}, {color.B}{alpha})")),
            ("HSL", $"hsl{a}({Hsl(color)}{alpha})"),
        ];
    }

    private static string Alpha(byte alpha)
    {
        double share = alpha / 255.0, shorter = Math.Round(share, 2);
        return (Math.Round(shorter * 255) == alpha ? shorter : Math.Round(share, 3)).ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Whole numbers when they still mean the same color, otherwise with as many decimals as that takes.</summary>
    private static string Hsl((byte A, byte R, byte G, byte B) color)
    {
        double red = color.R / 255.0, green = color.G / 255.0, blue = color.B / 255.0;
        double most = Math.Max(red, Math.Max(green, blue)), least = Math.Min(red, Math.Min(green, blue)), range = most - least;
        double lightness = (most + least) / 2;
        double saturation = range == 0 ? 0 : range / (1 - Math.Abs((2 * lightness) - 1));
        double hue = range == 0 ? 0
            : most == red ? (((green - blue) / range) + 6) % 6
            : most == green ? ((blue - red) / range) + 2
            : ((red - green) / range) + 4;
        for (int decimals = 0; ; decimals++)
        {
            double h = Math.Round(hue * 60, decimals), s = Math.Round(saturation * 100, decimals), l = Math.Round(lightness * 100, decimals);
            if (decimals == 2 || FromHsl(color.A, h, s / 100, l / 100) == color)
            {
                return string.Create(CultureInfo.InvariantCulture, $"{h}, {s}%, {l}%");
            }
        }
    }

    private static (byte A, byte R, byte G, byte B) FromHsl(byte alpha, double hue, double saturation, double lightness)
    {
        double reach = saturation * Math.Min(lightness, 1 - lightness);
        return (alpha, Channel(0), Channel(8), Channel(4));

        byte Channel(int start)
        {
            double place = (start + (hue / 30)) % 12;
            return (byte)Math.Round((lightness - (reach * Math.Clamp(Math.Min(place - 3, 9 - place), -1, 1))) * 255);
        }
    }

    private static bool TryAlpha(Group group, out byte alpha)
    {
        double share = 1;
        bool readable = !group.Success || TryNumber(group, 1, out share);
        alpha = (byte)Math.Round(share * 255);
        return readable;
    }

    private static bool TryNumber(Group group, double most, out double number) =>
        double.TryParse(group.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out number) && number >= 0 && number <= most;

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

    [GeneratedRegex(@"^hsla?\(\s*(\d*\.?\d+)\s*,\s*(\d*\.?\d+)%\s*,\s*(\d*\.?\d+)%\s*(?:,\s*(\d*\.?\d+)\s*)?\)$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex HslPattern();
}
