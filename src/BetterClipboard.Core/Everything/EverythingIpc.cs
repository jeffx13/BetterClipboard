using System.Buffers.Binary;
using System.Text;

namespace BetterClipboard.Core.Everything;

/// <summary>Everything's messages, as in its everything_ipc.h (SDK 2).</summary>
public static class EverythingIpc
{
    public const uint WmIpc = 0x0400;

    /// <summary>Until then Everything answers nothing at all, for minutes with a large index: ask this first.</summary>
    public const uint IsDbLoaded = 401;

    public const uint CopyDataCommandLineUtf8 = 0;

    public const uint CopyDataQuery2W = 18;

    private const uint RequestFullPath = 0x4;

    private const uint RequestRunCount = 0x400;

    private const uint RequestDateRun = 0x800;

    private const uint Fields = RequestFullPath | RequestRunCount | RequestDateRun;

    private const uint SortDateRunDescending = 26;

    private const uint ItemFolder = 0x1;

    private const int ShowNormal = 1;

    private const int QueryHeaderBytes = 28;

    private const int ReplyHeaderBytes = 20;

    private const int ReplyItemBytes = 8;

    public static string WindowClassFor(string? instance) =>
        "EVERYTHING_TASKBAR_NOTIFICATION" + (string.IsNullOrEmpty(instance) ? string.Empty : $"_({instance})");

    /// <summary>
    /// Asks for all matches, the last opened first. One query per reply window: a second one silently cancels the first, which then
    /// never gets an answer.
    /// </summary>
    public static byte[] EncodeQuery(nint replyWindow, uint replyId, string search)
    {
        const uint SearchFlags = 0, Offset = 0, AllResults = uint.MaxValue;
        uint[] header = [unchecked((uint)(long)replyWindow), replyId, SearchFlags, Offset, AllResults, Fields, SortDateRunDescending];
        var bytes = new byte[QueryHeaderBytes + (search.Length + 1) * 2];
        for (int i = 0; i < header.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), header[i]);
        }

        Encoding.Unicode.GetBytes(search, bytes.AsSpan(QueryHeaderBytes));
        return bytes;
    }

    public static byte[] EncodeCommandLine(string commandLine)
    {
        var bytes = new byte[4 + Encoding.UTF8.GetByteCount(commandLine) + 1];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, ShowNormal);
        Encoding.UTF8.GetBytes(commandLine, bytes.AsSpan(4));
        return bytes;
    }

    /// <exception cref="FormatException">It is cut off or none of its answers.</exception>
    public static IReadOnlyList<EverythingPick> DecodeReply(byte[] data)
    {
        try
        {
            using var reader = new BinaryReader(new MemoryStream(data), Encoding.Unicode);
            _ = reader.ReadUInt32(); // all matches; the next one counts those in this reply
            uint count = reader.ReadUInt32();
            _ = reader.ReadUInt32();
            uint fields = reader.ReadUInt32();
            _ = reader.ReadUInt32();

            // Checked before anything is set aside, so that a wrong count cannot take gigabytes.
            if ((fields & ~Fields) != 0 || count > (data.Length - ReplyHeaderBytes) / ReplyItemBytes)
            {
                throw new FormatException("Everything's answer has fields nobody asked for, or claims more items than it holds.");
            }

            var picks = new List<EverythingPick>((int)count);
            for (int i = 0; i < count; i++)
            {
                reader.BaseStream.Position = ReplyHeaderBytes + i * ReplyItemBytes;
                bool isFolder = (reader.ReadUInt32() & ItemFolder) != 0;
                reader.BaseStream.Position = reader.ReadUInt32();
                string path = (fields & RequestFullPath) != 0 ? ReadText(reader) : string.Empty;
                uint runCount = (fields & RequestRunCount) != 0 ? reader.ReadUInt32() : 0;
                var opened = (fields & RequestDateRun) != 0 ? FromFileTime(reader.ReadInt64()) : null;
                if (path.Length > 0)
                {
                    picks.Add(new EverythingPick(path, isFolder, Math.Max(1, runCount), opened));
                }
            }

            return picks;
        }
        catch (EndOfStreamException ex)
        {
            throw new FormatException("Everything's answer is cut off.", ex);
        }
    }

    internal static DateTimeOffset? FromFileTime(long fileTime) =>
        fileTime > 0 && fileTime <= DateTime.MaxValue.ToFileTimeUtc() ? new DateTimeOffset(DateTime.FromFileTimeUtc(fileTime)) : null;

    private static string ReadText(BinaryReader reader)
    {
        uint length = reader.ReadUInt32();
        long left = (reader.BaseStream.Length - reader.BaseStream.Position) / 2;
        if (length >= left)
        {
            throw new EndOfStreamException();
        }

        string text = Encoding.Unicode.GetString(reader.ReadBytes((int)length * 2));
        _ = reader.ReadUInt16(); // the 0 at its end
        return text;
    }
}
