using System.Globalization;
using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Content;

/// <summary>
/// Pictures saved for programs that want a file, in Windows' temporary folder: one folder per picture, so that saving it again
/// finds the earlier file and two pictures never share a name.
/// </summary>
public static class TempImageFiles
{
    private const int FolderNameLength = 12;
    private const string Unfinished = ".part";

    /// <param name="scope">Keeps an app run on other data apart; null for the normal one.</param>
    public static string RootIn(string tempPath, string? scope)
    {
        ArgumentException.ThrowIfNullOrEmpty(tempPath);
        return Path.Combine(tempPath, "BetterClipboard", scope ?? string.Empty, "Images");
    }

    public static string FolderFor(string root, string contentHash)
    {
        ArgumentException.ThrowIfNullOrEmpty(root);
        ArgumentException.ThrowIfNullOrEmpty(contentHash);
        string name = contentHash.Length > FolderNameLength ? contentHash[..FolderNameLength] : contentHash;
        return IsPlainName(name) ? Path.Combine(root, name) : throw new ArgumentException("A content hash must be a plain name.", nameof(contentHash));
    }

    public static string FileNameFor(SourceFile? file, DateTimeOffset copiedUtc, TimeZoneInfo zone)
    {
        string stem = Path.GetFileNameWithoutExtension(file?.Name) ?? string.Empty;
        stem = string.Concat(stem.Split(Path.GetInvalidFileNameChars())).Trim().TrimEnd('.');
        return stem.Length > 0
            ? stem + ".png"
            : TimeZoneInfo.ConvertTime(copiedUtc, zone).ToString("'Image 'yyyy-MM-dd HHmmss'.png'", CultureInfo.InvariantCulture);
    }

    public static string Save(string root, string contentHash, string fileName, byte[] png, DateTimeOffset nowUtc)
    {
        ArgumentException.ThrowIfNullOrEmpty(fileName);
        if (!IsPlainName(fileName))
        {
            throw new ArgumentException("The file name must be a plain name.", nameof(fileName));
        }

        string folder = Directory.CreateDirectory(FolderFor(root, contentHash)).FullName;
        string path = Path.Combine(folder, fileName);
        for (int number = 2; Path.Exists(path); number++)
        {
            if (HoldsSameBytes(path, png))
            {
                File.SetLastWriteTimeUtc(path, nowUtc.UtcDateTime);
                return path;
            }

            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(fileName)} ({number.ToString(CultureInfo.InvariantCulture)}){Path.GetExtension(fileName)}");
        }

        // Renamed when complete: another program must never read half a picture.
        File.WriteAllBytes(path + Unfinished, png);
        File.Move(path + Unfinished, path, overwrite: false);
        return path;
    }

    public static int Clean(string root, DateTimeOffset nowUtc, int keepDays)
    {
        if (!Directory.Exists(root))
        {
            return 0;
        }

        int deleted = 0;
        var everything = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in new DirectoryInfo(root).EnumerateFiles("*", everything))
        {
            var age = nowUtc - file.LastWriteTimeUtc;
            bool isUnfinished = file.Name.EndsWith(Unfinished, StringComparison.OrdinalIgnoreCase) && age >= TimeSpan.FromHours(1);
            if ((isUnfinished || age >= TimeSpan.FromDays(keepDays)) && TryDelete(file) && !isUnfinished)
            {
                deleted++;
            }
        }

        // The deepest first: a folder may become empty by it.
        foreach (var folder in new DirectoryInfo(root).EnumerateDirectories("*", everything).OrderByDescending(folder => folder.FullName.Length))
        {
            TryDelete(folder);
        }

        return deleted;
    }

    private static bool TryDelete(FileSystemInfo item)
    {
        try
        {
            // A folder that still holds something refuses.
            item.Delete();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool IsPlainName(string name) => name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && name is not ("." or "..");

    private static bool HoldsSameBytes(string path, byte[] bytes)
    {
        try
        {
            return new FileInfo(path) is { Exists: true } file && file.Length == bytes.LongLength && File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
