using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Services;

public enum PinnedTransferError
{
    NoPassword,
    NotAnExport,
    UnsupportedVersion,
    Damaged,
    WrongPasswordOrDamaged,
}

public sealed class PinnedTransferException(PinnedTransferError error) : Exception(MessageOf(error))
{
    public PinnedTransferError Error => error;

    public static string MessageOf(PinnedTransferError error) => error switch
    {
        PinnedTransferError.NoPassword => "A password is needed.",
        PinnedTransferError.NotAnExport => "The file was not exported by BetterClipboard.",
        PinnedTransferError.UnsupportedVersion => "The file was written by a newer version of BetterClipboard.",
        PinnedTransferError.Damaged => "The file is cut short or damaged.",
        _ => "The password is wrong, or the file was changed.",
    };
}

/// <summary>The file for pinned and grouped items.</summary>
public static class PinnedTransfer
{
    /// <summary>In place of the time of the pin: the item is only in a group. Versions that do not know this pin it.</summary>
    private const long NotPinned = 0;

    private const int Iterations = 600_000;

    private const int MaxIterations = 20_000_000;
    private const byte Version = 1;
    private const int TagSize = 16;

    // Header, authenticated: magic 8, version 1, iterations 4, salt 16, nonce 12, length 8; then body, tag.
    private const int IterationsAt = 9;
    private const int SaltAt = 13;
    private const int SaltSize = 16;
    private const int NonceAt = 29;
    private const int NonceSize = 12;
    private const int LengthAt = 41;
    private const int HeaderSize = 49;

    private static ReadOnlySpan<byte> Magic => "BCPINNED"u8;

    public static int Export(ClipStore store, string path, string password)
    {
        RequirePassword(password);
        var export = store.ReadPinned();
        if (export.Clips.Count == 0)
        {
            return 0;
        }

        string temp = path + ".part";
        try
        {
            File.WriteAllBytes(temp, Seal(export, password));
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }

        return export.Clips.Count;
    }

    public static PinnedExport Read(string path, string password)
    {
        RequirePassword(password);
        return Open(File.ReadAllBytes(path), password);
    }

    public static PinnedImportResult Apply(ClipStore store, PinnedExport export, DateTimeOffset now)
    {
        try
        {
            return store.ImportPinned(export, now);
        }
        catch (ArgumentException)
        {
            throw new PinnedTransferException(PinnedTransferError.Damaged);
        }
    }

    public static PinnedExport Open(byte[] file, string password)
    {
        RequirePassword(password);
        if (!file.AsSpan().StartsWith(Magic))
        {
            throw new PinnedTransferException(PinnedTransferError.NotAnExport);
        }

        if (file.Length < HeaderSize + TagSize)
        {
            throw new PinnedTransferException(PinnedTransferError.Damaged);
        }

        var header = file.AsSpan(0, HeaderSize);
        if (header[Magic.Length] != Version)
        {
            throw new PinnedTransferException(header[Magic.Length] > Version ? PinnedTransferError.UnsupportedVersion : PinnedTransferError.NotAnExport);
        }

        int iterations = BinaryPrimitives.ReadInt32LittleEndian(header[IterationsAt..]);
        long length = BinaryPrimitives.ReadInt64LittleEndian(header[LengthAt..]);
        if (iterations is < Iterations or > MaxIterations || length != file.Length - HeaderSize - TagSize)
        {
            throw new PinnedTransferException(PinnedTransferError.Damaged);
        }

        var body = new byte[length];
        byte[] key = DeriveKey(password, header.Slice(SaltAt, SaltSize), iterations);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Decrypt(header.Slice(NonceAt, NonceSize), file.AsSpan(HeaderSize, body.Length), file.AsSpan(HeaderSize + body.Length, TagSize), body, header);
        }
        catch (CryptographicException)
        {
            throw new PinnedTransferException(PinnedTransferError.WrongPasswordOrDamaged);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        try
        {
            return Deserialize(body);
        }
        catch (Exception ex) when (ex is EndOfStreamException or InvalidDataException or ArgumentException or FormatException or OverflowException)
        {
            throw new PinnedTransferException(PinnedTransferError.Damaged);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(body);
        }
    }

    private static byte[] Seal(PinnedExport export, string password)
    {
        byte[] body = Serialize(export);
        var file = new byte[HeaderSize + body.Length + TagSize];
        var header = file.AsSpan(0, HeaderSize);
        Magic.CopyTo(header);
        header[Magic.Length] = Version;
        BinaryPrimitives.WriteInt32LittleEndian(header[IterationsAt..], Iterations);
        RandomNumberGenerator.Fill(header.Slice(SaltAt, SaltSize + NonceSize));
        BinaryPrimitives.WriteInt64LittleEndian(header[LengthAt..], body.Length);

        byte[] key = DeriveKey(password, header.Slice(SaltAt, SaltSize), Iterations);
        try
        {
            using var aes = new AesGcm(key, TagSize);
            aes.Encrypt(header.Slice(NonceAt, NonceSize), body, file.AsSpan(HeaderSize, body.Length), file.AsSpan(HeaderSize + body.Length, TagSize), header);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }

        return file;
    }

    private static void RequirePassword(string password)
    {
        if (string.IsNullOrEmpty(password))
        {
            throw new PinnedTransferException(PinnedTransferError.NoPassword);
        }
    }

    private static byte[] DeriveKey(string password, ReadOnlySpan<byte> salt, int iterations) =>
        Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)), salt, iterations, HashAlgorithmName.SHA256, 32);

    private static byte[] Serialize(PinnedExport export)
    {
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            WriteList(writer, export.Groups, group =>
            {
                writer.Write(group.Name);
                writer.Write(group.Glyph);
            });
            WriteList(writer, export.Clips, clip =>
            {
                writer.Write((int)clip.Kind);
                writer.Write(clip.Preview);
                writer.Write(clip.SearchText);
                writer.Write(clip.ContentHash);
                writer.Write(clip.CreatedUtc.ToUnixTimeMilliseconds());
                writer.Write(clip.LastUsedUtc.ToUnixTimeMilliseconds());
                writer.Write(clip.UseCount);
                writer.Write(clip.PinnedUtc?.ToUnixTimeMilliseconds() ?? NotPinned);
                writer.Write((int)clip.Origin);
                WriteOptional(writer, clip.SourceAppName);
                WriteOptional(writer, clip.SourceAppPath);
                writer.Write(clip.ImageWidth ?? -1);
                writer.Write(clip.ImageHeight ?? -1);
                WriteBytes(writer, clip.Thumbnail);
                writer.Write(clip.PathCount);
                WriteOptional(writer, clip.SourceTitle);
                writer.Write(clip.Title is not null);
                if (clip.Title is { } title)
                {
                    writer.Write(title);

                    // Read by earlier versions, which let a title stand elsewhere or replace the source.
                    writer.Write(0);
                    writer.Write(false);
                }

                WriteList(writer, clip.Formats, format =>
                {
                    writer.Write(format.Name);
                    WriteBytes(writer, format.Data);
                });
                WriteList(writer, clip.GroupNames, writer.Write);
            });
        }

        return stream.ToArray();
    }

    private static void WriteList<T>(BinaryWriter writer, IReadOnlyList<T> items, Action<T> write)
    {
        writer.Write(items.Count);
        foreach (var item in items)
        {
            write(item);
        }
    }

    private static PinnedExport Deserialize(byte[] body)
    {
        using var reader = new BinaryReader(new MemoryStream(body), Encoding.UTF8);
        var groups = ReadList(reader, () => new PinnedGroupRecord(reader.ReadString(), reader.ReadString()));
        var clips = ReadList(reader, () => ReadClip(reader, body.Length));
        return reader.BaseStream.Position == body.Length ? new PinnedExport(groups, clips) : throw new InvalidDataException();
    }

    private static PinnedClipRecord ReadClip(BinaryReader reader, int limit)
    {
        var kind = ReadDefined<ClipKind>(reader.ReadInt32());
        string preview = reader.ReadString();
        string search = reader.ReadString();
        string hash = reader.ReadString();
        if (hash.Length is 0 or > 256)
        {
            throw new InvalidDataException();
        }

        var created = DateTimeOffset.FromUnixTimeMilliseconds(reader.ReadInt64());
        var used = DateTimeOffset.FromUnixTimeMilliseconds(reader.ReadInt64());
        int useCount = reader.ReadInt32();
        long pinned = reader.ReadInt64();
        var origin = ReadDefined<ClipOrigin>(reader.ReadInt32());
        string? sourceName = ReadOptional(reader);
        string? sourcePath = ReadOptional(reader);
        int width = reader.ReadInt32();
        int height = reader.ReadInt32();
        byte[]? thumbnail = ReadBytes(reader, limit);
        int pathCount = reader.ReadInt32();
        string? sourceTitle = ReadOptional(reader);
        string? title = null;
        if (reader.ReadBoolean())
        {
            title = reader.ReadString();
            _ = reader.ReadInt32();
            _ = reader.ReadBoolean();
        }
        var formats = ReadList(reader, () => new ClipFormatData(reader.ReadString(), ReadBytes(reader, limit) ?? throw new InvalidDataException()));
        if (formats.Count == 0)
        {
            throw new InvalidDataException();
        }

        var groupNames = ReadList(reader, reader.ReadString);
        return new PinnedClipRecord(
            kind, preview, search, hash, created, used, useCount, pinned == NotPinned ? null : DateTimeOffset.FromUnixTimeMilliseconds(pinned), origin, sourceName, sourcePath,
            width < 0 ? null : width, height < 0 ? null : height, thumbnail, pathCount, sourceTitle, title, formats, groupNames);
    }

    private static List<T> ReadList<T>(BinaryReader reader, Func<T> read)
    {
        var list = new List<T>();
        for (int count = reader.ReadInt32(); count > 0; count--)
        {
            list.Add(read());
        }

        return list;
    }

    private static void WriteOptional(BinaryWriter writer, string? text)
    {
        writer.Write(text is not null);
        if (text is not null)
        {
            writer.Write(text);
        }
    }

    private static string? ReadOptional(BinaryReader reader) => reader.ReadBoolean() ? reader.ReadString() : null;

    private static void WriteBytes(BinaryWriter writer, byte[]? data)
    {
        writer.Write(data is null ? -1 : data.Length);
        if (data is not null)
        {
            writer.Write(data);
        }
    }

    private static byte[]? ReadBytes(BinaryReader reader, int limit)
    {
        int length = reader.ReadInt32();
        if (length < -1 || length > limit)
        {
            throw new InvalidDataException();
        }

        if (length == -1)
        {
            return null;
        }

        var data = reader.ReadBytes(length);
        return data.Length == length ? data : throw new EndOfStreamException();
    }

    private static T ReadDefined<T>(int value) where T : struct, Enum =>
        Enum.IsDefined(typeof(T), value) ? (T)Enum.ToObject(typeof(T), value) : throw new InvalidDataException();
}
