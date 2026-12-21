using System.Text;

namespace BetterClipboard.Core.Content;

public static class OcrText
{
    public static string RemoveSpacesBetweenCjk(string line)
    {
        var runes = line.Trim().EnumerateRunes().ToArray();
        var result = new StringBuilder(line.Length);
        for (int i = 0; i < runes.Length; i++)
        {
            if (runes[i].Value != ' ')
            {
                result.Append(runes[i].ToString());
                continue;
            }

            int end = i;
            while (end < runes.Length && runes[end].Value == ' ')
            {
                end++;
            }

            if (!(IsCjk(runes[i - 1]) && IsCjk(runes[end])))
            {
                result.Append(' ', end - i);
            }

            i = end - 1;
        }

        return result.ToString();
    }

    public static bool ContainsCjk(string text) => text.EnumerateRunes().Any(IsCjk);

    internal static bool IsCjk(Rune rune) => rune.Value is
        (>= 0x2E80 and <= 0x2FDF) or (>= 0x3000 and <= 0x30FF) or (>= 0x3100 and <= 0x312F) or (>= 0x31F0 and <= 0x31FF)
        or (>= 0x3400 and <= 0x4DBF) or (>= 0x4E00 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF) or (>= 0xFF00 and <= 0xFFEF)
        or (>= 0x20000 and <= 0x323AF);
}
