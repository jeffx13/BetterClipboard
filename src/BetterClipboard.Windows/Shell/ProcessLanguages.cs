using System.Runtime.InteropServices;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Shell;

/// <summary>Makes WinUI's own texts, such as a text box's menu, follow the app's language instead of Windows'.</summary>
public static class ProcessLanguages
{
    /// <param name="languageNames">Empty leaves the choice to Windows.</param>
    public static bool TryPrefer(IReadOnlyList<string> languageNames, out int win32Error)
    {
        win32Error = 0;

        // A NUL inside a name would end the list early and hand Windows a different list than the one asked for.
        var names = languageNames.Where(name => !string.IsNullOrWhiteSpace(name) && !name.Contains('\0', StringComparison.Ordinal)).ToArray();
        if (names.Length == 0)
        {
            return false;
        }

        // A multi-string: every name ends with a NUL, and the marshaller's terminating NUL closes the list.
        string buffer = string.Concat(names.Select(name => name + "\0"));
        if (!SetProcessPreferredUILanguages(MUI_LANGUAGE_NAME, buffer, out uint accepted))
        {
            // Read before any other call can overwrite it.
            win32Error = Marshal.GetLastPInvokeError();
            return false;
        }

        return accepted > 0;
    }
}
