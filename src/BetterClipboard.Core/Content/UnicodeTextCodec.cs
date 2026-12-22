using System.Text;

namespace BetterClipboard.Core.Content;

public static class UnicodeTextCodec
{
    /// <summary>
    /// The memory block is often larger than the text, and some programs leave garbage after the end: everything after the first
    /// NUL is ignored.
    /// </summary>
    public static string Decode(ReadOnlySpan<byte> data)
    {
        // A NUL byte inside a character ('A' is 41 00) is not the end.
        int usable = data.Length & ~1;
        int end = usable;
        for (int i = 0; i + 1 < usable; i += 2)
        {
            if (data[i] == 0 && data[i + 1] == 0)
            {
                end = i;
                break;
            }
        }

        return Encoding.Unicode.GetString(data[..end]);
    }

    public static byte[] Encode(string text)
    {
        var bytes = new byte[(text.Length + 1) * 2];
        Encoding.Unicode.GetBytes(text, 0, text.Length, bytes, 0);
        return bytes;
    }
}
