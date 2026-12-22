using System.Buffers.Binary;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Content;

public static class ReplayFormats
{
    private const uint DropEffectCopy = 1;

    /// <summary>What was cut then must not be moved now: the drop effect becomes "copy".</summary>
    /// <returns>Empty when nothing fits, such as the plain text of a picture.</returns>
    public static IReadOnlyList<ClipFormatData> Prepare(IReadOnlyList<ClipFormatData> stored, bool plainTextOnly)
    {
        if (plainTextOnly)
        {
            var text = stored.FirstOrDefault(f => f.Name == ClipFormatNames.UnicodeText);
            if (text is not null)
            {
                return [text];
            }

            var drop = stored.FirstOrDefault(f => f.Name == ClipFormatNames.HDrop);
            if (drop is not null && DropFilesCodec.Decode(drop.Data) is { Count: > 0 } paths)
            {
                return [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(string.Join(Environment.NewLine, paths)))];
            }

            return [];
        }

        var result = new List<ClipFormatData>(stored.Count);
        foreach (var format in stored)
        {
            if (ClipFormatNames.IsPrivacyMarker(format.Name))
            {
                continue;
            }

            if (format.Name == ClipFormatNames.PreferredDropEffect)
            {
                var copy = new byte[4];
                BinaryPrimitives.WriteUInt32LittleEndian(copy, DropEffectCopy);
                result.Add(new ClipFormatData(format.Name, copy));
                continue;
            }

            result.Add(format);
        }

        return result;
    }

    /// <summary>The formats for files that are not in the history. Without the drop effect, Explorer would move them.</summary>
    public static IReadOnlyList<ClipFormatData> ForFiles(IReadOnlyList<string> paths, bool plainTextOnly)
    {
        if (paths.Count == 0 || paths.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException("At least one non-blank path is required.", nameof(paths));
        }

        if (plainTextOnly)
        {
            return [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(string.Join("\r\n", paths)))];
        }

        var copy = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(copy, DropEffectCopy);
        return
        [
            new ClipFormatData(ClipFormatNames.HDrop, DropFilesCodec.Encode(paths)),
            new ClipFormatData(ClipFormatNames.PreferredDropEffect, copy),
        ];
    }
}
