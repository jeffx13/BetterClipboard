using System.Reflection;
using ZstdSharp;

namespace BetterClipboard.Core.Search;

internal static class PinyinTable
{
    private const string ResourceName = "BetterClipboard.Core.Search.PinyinTable.zst";

    private static readonly Lazy<string[]?[]> Table = new(Load, LazyThreadSafetyMode.ExecutionAndPublication);

    public static string[]? ReadingsOf(char c) => Table.Value[c];

    private static string[]?[] Load()
    {
        using var packed = typeof(PinyinTable).Assembly.GetManifestResourceStream(ResourceName)!;
        using var text = new StreamReader(new DecompressionStream(packed), System.Text.Encoding.ASCII);
        var table = new string[0x10000][];
        var interned = new Dictionary<string, string>(StringComparer.Ordinal);
        for (string? line = text.ReadLine(); line is not null; line = text.ReadLine())
        {
            var readings = line[5..].Split(',');
            for (int i = 0; i < readings.Length; i++)
            {
                readings[i] = interned.TryAdd(readings[i], readings[i]) ? readings[i] : interned[readings[i]];
            }

            table[Convert.ToInt32(line[..4], 16)] = readings;
        }

        return table;
    }
}
