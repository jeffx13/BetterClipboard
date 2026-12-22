namespace BetterClipboard.Core.Model;

/// <summary>The file a picture was saved as, as it was when read; it may be gone since.</summary>
/// <param name="Format">What the bytes are; the name can say something else.</param>
public sealed record SourceFile(string Path, long? SizeBytes, DateTimeOffset? CreatedUtc, DateTimeOffset? ModifiedUtc, string? Format)
{
    /// <summary>The file's name with its extension ("ShareX_x1.png"), or the whole path when it has no name part.</summary>
    public string Name => System.IO.Path.GetFileName(Path) is { Length: > 0 } name ? name : Path;

    /// <summary>The extension including its dot (".png"), or an empty string when the name has none.</summary>
    public string Extension => System.IO.Path.GetExtension(Path);

    /// <summary>The folder the file is in, or <see langword="null"/> for a path without one (a bare name).</summary>
    public string? Folder => System.IO.Path.GetDirectoryName(Path) is { Length: > 0 } folder ? folder : null;

    public static SourceFile FromDisk(FileInfo info, ReadOnlySpan<byte> header)
    {
        return new SourceFile(
            info.FullName,
            info.Exists ? info.Length : header.Length,
            Known(info.CreationTimeUtc),
            Known(info.LastWriteTimeUtc),
            Content.ImageFileFormat.Detect(header));

        // FILETIME 0 (1601-01-01) is how Windows reports "no time kept"; anything before 1980 is no screenshot's date either.
        static DateTimeOffset? Known(DateTime utc) => utc.Year < 1980 ? null : new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc));
    }
}
