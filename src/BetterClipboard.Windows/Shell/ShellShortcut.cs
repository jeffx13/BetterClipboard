using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace BetterClipboard.Windows.Shell;

/// <summary>Where a shortcut points, read by the object Explorer uses. Not on the UI thread.</summary>
internal static class ShellShortcut
{
    /// <returns>Null when it is no shortcut or points to something that is no file.</returns>
    internal static string? ReadTarget(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var target = new StringBuilder(32_768);
        object link = new ShellLink();
        try
        {
            ((IPersistFile)link).Load(path, 0);
            ((IShellLink)link).GetPath(target, target.Capacity, 0, 0);
            return target.Length > 0 ? target.ToString() : null;
        }
        catch (COMException)
        {
            return null;
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }
    }

    [ComImport]
    [Guid("00021401-0000-0000-C000-000000000046")]
    private sealed class ShellLink;

    /// <summary>Only its first method; the others are not declared.</summary>
    [ComImport]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int size, nint data, uint flags);
    }
}
