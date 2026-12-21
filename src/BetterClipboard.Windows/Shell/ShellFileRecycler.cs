using System.Runtime.InteropServices;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Services;
using BetterClipboard.Windows.Interop;

namespace BetterClipboard.Windows.Shell;

public sealed class ShellFileRecycler : IFileRecycler
{
    public FileStamp? Stamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return FileOnDisk.Check(path) == FilePresence.OnDisk && info.Exists && info.LastWriteTimeUtc.Year >= 1980
                ? new FileStamp(info.Length, info.LastWriteTimeUtc)
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public Task<RecycleResult> RecycleAsync(IReadOnlyList<string> paths) => Task.Run(() =>
    {
        int moved = paths.Count(TryRecycle);
        return new RecycleResult(moved, paths.Count - moved);
    });

    private static bool TryRecycle(string path)
    {
        var from = Marshal.StringToHGlobalUni(path + "\0");
        try
        {
            var operation = new NativeMethods.SHFILEOPSTRUCT
            {
                wFunc = NativeMethods.FO_DELETE,
                pFrom = from,
                fFlags = (ushort)(NativeMethods.FOF_ALLOWUNDO | NativeMethods.FOF_NOCONFIRMATION | NativeMethods.FOF_NOERRORUI | NativeMethods.FOF_SILENT),
            };
            int code = NativeMethods.SHFileOperation(ref operation);
            if (code != 0 || operation.fAnyOperationsAborted != 0)
            {
                AppLog.Warn($"The shell could not move a screenshot file to the Recycle Bin (code 0x{code:X}).");
                return false;
            }

            return !File.Exists(path);
        }
        finally
        {
            Marshal.FreeHGlobal(from);
        }
    }
}
