namespace BetterClipboard.Core.Services;

public readonly record struct FileStamp(long Length, DateTimeOffset Modified);

public readonly record struct RecycleResult(int Moved, int Failed);

public interface IFileRecycler
{
    FileStamp? Stamp(string path);

    Task<RecycleResult> RecycleAsync(IReadOnlyList<string> paths);
}
