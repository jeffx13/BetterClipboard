using System.Runtime.InteropServices;

namespace BetterClipboard.Windows.Interop;

internal static partial class NativeMethods
{
    internal const int ASSOCSTR_COMMAND = 1;

    /// <summary>Apps from the Microsoft Store run a verb through an object instead of a command.</summary>
    internal const int ASSOCSTR_DELEGATEEXECUTE = 18;

    /// <param name="pszOut">Null asks only whether there is one.</param>
    [LibraryImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", StringMarshalling = StringMarshalling.Utf16)]
    internal static unsafe partial int AssocQueryString(uint flags, int str, string pszAssoc, string? pszExtra, char* pszOut, ref uint pcchOut);
}
