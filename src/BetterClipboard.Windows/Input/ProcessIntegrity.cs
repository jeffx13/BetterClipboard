using System.Runtime.InteropServices;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Input;

/// <summary>Windows drops keys sent to a program with more rights, so that is asked before typing.</summary>
public static class ProcessIntegrity
{
    public const int High = 0x3000;

    private static readonly Lazy<int?> CurrentLevel = new(() => OfProcessHandle(GetCurrentProcess()));

    /// <summary>Null when it cannot be read.</summary>
    public static int? Current => CurrentLevel.Value;

    /// <returns>Null when the process is gone or cannot be asked.</returns>
    public static int? OfProcess(uint processId)
    {
        // Allowed for programs of the same user that run as administrator, too.
        nint process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            return OfProcessHandle(process);
        }
        finally
        {
            CloseHandle(process);
        }
    }

    /// <returns>Null when the window is gone or cannot be asked.</returns>
    public static int? OfWindow(nint window)
    {
        if (window == 0)
        {
            return null;
        }

        GetWindowThreadProcessId(window, out uint processId);
        return processId == 0 ? null : OfProcess(processId);
    }

    public static bool IsAboveCurrent(nint window) => OfWindow(window) is { } target && Current is { } own && target > own;

    /// <returns>Null when it cannot be read.</returns>
    private static int? OfProcessHandle(nint process)
    {
        if (!OpenProcessToken(process, TOKEN_QUERY, out nint token))
        {
            return null;
        }

        try
        {
            return OfToken(token);
        }
        finally
        {
            CloseHandle(token);
        }
    }

    /// <returns>Null when it cannot be read.</returns>
    private static int? OfToken(nint token)
    {
        GetTokenInformation(token, TokenIntegrityLevel, 0, 0, out int size);
        if (size <= 0)
        {
            return null;
        }

        nint buffer = Marshal.AllocHGlobal(size);
        try
        {
            if (!GetTokenInformation(token, TokenIntegrityLevel, buffer, size, out _))
            {
                return null;
            }

            // The label begins with a pointer to its SID, whose last part is the level.
            nint sid = Marshal.ReadIntPtr(buffer);
            int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            return count == 0 ? null : Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }
}
