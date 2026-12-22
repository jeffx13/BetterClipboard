using System.Buffers.Binary;
using System.Text;

namespace BetterClipboard.Core.Content;

/// <summary>
/// CF_HDROP: a DROPFILES header, then the paths, each ended by a NUL and the last by two. What it says is checked: any program can
/// put it on the clipboard.
/// </summary>
public static class DropFilesCodec
{
    public const int HeaderSize = 20;

    public static IReadOnlyList<string> Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < HeaderSize)
        {
            return [];
        }

        uint offset = BinaryPrimitives.ReadUInt32LittleEndian(data);
        bool wide = BinaryPrimitives.ReadInt32LittleEndian(data[16..]) != 0;
        if (offset < HeaderSize || offset >= data.Length)
        {
            return [];
        }

        var list = data[(int)offset..];
        var paths = new List<string>();
        if (wide)
        {
            // Walk UTF-16 code units; each path ends at a NUL unit and the list ends at an empty path.
            int start = 0;
            for (int i = 0; i + 1 < list.Length; i += 2)
            {
                if (list[i] != 0 || list[i + 1] != 0)
                {
                    continue;
                }

                if (i == start)
                {
                    break;
                }

                paths.Add(Encoding.Unicode.GetString(list[start..i]));
                start = i + 2;
            }
        }
        else
        {
            // Only very old programs send ANSI, in a code page nobody tells: Latin-1 gets at least plain ASCII paths right.
            int start = 0;
            for (int i = 0; i < list.Length; i++)
            {
                if (list[i] != 0)
                {
                    continue;
                }

                if (i == start)
                {
                    break;
                }

                paths.Add(Encoding.Latin1.GetString(list[start..i]));
                start = i + 1;
            }
        }

        return paths;
    }

    public static byte[] Encode(IEnumerable<string> paths)
    {
        var builder = new StringBuilder();
        foreach (var path in paths)
        {
            if (string.IsNullOrEmpty(path) || path.Contains('\0'))
            {
                throw new ArgumentException("Drop-file paths must be non-empty and must not contain NUL.", nameof(paths));
            }

            builder.Append(path).Append('\0');
        }

        // Final empty string terminates the list (double NUL).
        builder.Append('\0');
        var listBytes = Encoding.Unicode.GetBytes(builder.ToString());
        var result = new byte[HeaderSize + listBytes.Length];
        BinaryPrimitives.WriteUInt32LittleEndian(result, HeaderSize);
        BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(16), 1);
        listBytes.CopyTo(result, HeaderSize);
        return result;
    }
}
