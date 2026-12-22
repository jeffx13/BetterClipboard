using System.Globalization;
using System.Text;

namespace BetterClipboard.Core.Content;

/// <summary>CF_HTML: a header with byte offsets, then the page. Programs get the offsets wrong in every way, so each step has a fallback.</summary>
public static class HtmlClipboardFormat
{
    public static string ExtractFragment(ReadOnlySpan<byte> data)
    {
        // Some producers include the terminating NUL in the payload.
        int length = data.IndexOf((byte)0);
        if (length >= 0)
        {
            data = data[..length];
        }

        var header = ReadHeader(data, out int headerEnd);
        if (TrySlice(data, header, "StartFragment", "EndFragment", out var fragment) ||
            TrySlice(data, header, "StartHTML", "EndHTML", out fragment))
        {
            return Encoding.UTF8.GetString(fragment);
        }

        return Encoding.UTF8.GetString(data[headerEnd..]);
    }

    private static Dictionary<string, long> ReadHeader(ReadOnlySpan<byte> data, out int headerEnd)
    {
        var values = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        int position = 0;
        while (position < data.Length && data[position] != (byte)'<')
        {
            int lineEnd = data[position..].IndexOfAny((byte)'\r', (byte)'\n');
            var line = lineEnd < 0 ? data[position..] : data.Slice(position, lineEnd);
            int colon = line.IndexOf((byte)':');
            if (colon <= 0)
            {
                break; // not a header line: the document starts here
            }

            var key = Encoding.ASCII.GetString(line[..colon]).Trim();
            if (long.TryParse(Encoding.ASCII.GetString(line[(colon + 1)..]).Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long value))
            {
                values[key] = value;
            }

            position += lineEnd < 0 ? line.Length : lineEnd;
            while (position < data.Length && data[position] is (byte)'\r' or (byte)'\n')
            {
                position++;
            }
        }

        headerEnd = position;
        return values;
    }

    private static bool TrySlice(ReadOnlySpan<byte> data, Dictionary<string, long> header, string startKey, string endKey, out ReadOnlySpan<byte> slice)
    {
        slice = default;
        if (!header.TryGetValue(startKey, out long start) || !header.TryGetValue(endKey, out long end) ||
            start < 0 || end <= start || start >= data.Length)
        {
            return false;
        }

        slice = data[(int)start..(int)Math.Min(end, data.Length)];
        return true;
    }
}
