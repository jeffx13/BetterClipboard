using BetterClipboard.Core.Content;

namespace BetterClipboard.Core.Everything;

/// <summary>One row a file: Everything keeps how often and when it was opened last, not each time.</summary>
public sealed record EverythingPick(string FullPath, bool IsFolder, uint RunCount, DateTimeOffset? LastOpened)
{
    public string FilesHash => ContentHasher.ForFiles([FullPath]);

    public string Name
    {
        get
        {
            var trimmed = FullPath.TrimEnd('\\', '/');
            var name = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(name) ? FullPath : name;
        }
    }

    public string? Folder => Path.GetDirectoryName(FullPath.TrimEnd('\\', '/'));
}
