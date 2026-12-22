using System.Runtime.InteropServices;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Integrations;

/// <summary>
/// Asks one running Notepad++ which documents it has. It writes their paths into memory of its own process, so a small piece is set
/// aside there and read from here. Every message has a time limit.
/// </summary>
public sealed class NotepadPlusPlusClient : IDisposable
{
    public const string WindowClass = "Notepad++";

    private const int BufferBytes = 65536;

    private const uint MessageTimeoutMs = 500;

    private nint process;

    private nint buffer;

    private bool disposed;

    private NotepadPlusPlusClient(nint window, uint processId, nint process, string executablePath)
    {
        Window = window;
        ProcessId = processId;
        this.process = process;
        ExecutablePath = executablePath;
    }

    public nint Window { get; }

    public uint ProcessId { get; }

    public string ExecutablePath { get; }

    public static IReadOnlyList<(nint Window, uint ProcessId)> FindWindows(string windowClass = WindowClass)
    {
        var found = new List<(nint, uint)>();
        nint window = 0;
        for (int guard = 0; guard < 64; guard++)
        {
            window = FindWindowEx(0, window, windowClass, null);
            if (window == 0)
            {
                break;
            }

            if (GetWindowThreadProcessId(window, out uint processId) != 0 && processId != 0)
            {
                found.Add((window, processId));
            }
        }

        return found;
    }

    /// <param name="problem">Why not; null when it worked.</param>
    public static NotepadPlusPlusClient? TryOpen(nint window, uint processId, Func<uint, ProgramCheck>? verify, out string? problem)
    {
        var program = (verify ?? SignedProgram.NotepadPlusPlus.CheckProcess)(processId);
        if (program.ExecutablePath is null || !program.IsTrusted)
        {
            problem = program.Problem;
            return null;
        }

        nint handle = OpenProcess(PROCESS_VM_OPERATION | PROCESS_VM_READ | PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (handle == 0)
        {
            problem = Marshal.GetLastPInvokeErrorMessage();
            return null;
        }

        problem = null;
        return new NotepadPlusPlusClient(window, processId, handle, program.ExecutablePath);
    }

    public unsafe string Title()
    {
        int length = Math.Clamp(GetWindowTextLength(Window), 0, 32767);
        if (length == 0)
        {
            return string.Empty;
        }

        var chars = new char[length + 1];
        fixed (char* pointer = chars)
        {
            int copied = GetWindowText(Window, pointer, chars.Length);
            return new string(pointer, 0, Math.Max(0, copied));
        }
    }

    public int? OpenCount() => Send(NPPM_GETNBOPENFILES, 0, 0) is { } count ? (int)count : null;

    public long? CurrentId() => Send(NPPM_GETCURRENTBUFFERID, 0, 0);

    public (IReadOnlyList<long> Ids, long Current)? Documents()
    {
        var ids = new List<long>();
        for (int view = 0; view < 2; view++)
        {
            // NPPM_GETNBOPENFILES counts views as 1 (main) and 2 (second); NPPM_GETBUFFERIDFROMPOS numbers them 0 and 1.
            if (Send(NPPM_GETNBOPENFILES, 0, view + 1) is not { } count)
            {
                return null;
            }

            for (int index = 0; index < count && index < 100_000; index++)
            {
                if (Send(NPPM_GETBUFFERIDFROMPOS, index, view) is not { } id)
                {
                    return null;
                }

                if (id != 0)
                {
                    ids.Add(id);
                }
            }
        }

        return Send(NPPM_GETCURRENTBUFFERID, 0, 0) is { } current ? (ids, current) : null;
    }

    /// <returns>Null when there is none or no answer.</returns>
    public unsafe string? PathOf(long bufferId)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Send(NPPM_GETFULLPATHFROMBUFFERID, (nint)bufferId, 0) is not { } length || length < 0 || (length + 1) * 2 > BufferBytes)
        {
            // Unknown id (-1), no answer, or a path longer than the buffer: Notepad++ would copy past its end.
            return null;
        }

        if (buffer == 0)
        {
            buffer = VirtualAllocEx(process, 0, BufferBytes, MEM_COMMIT_RESERVE, PAGE_READWRITE);
            if (buffer == 0)
            {
                return null;
            }
        }

        if (Send(NPPM_GETFULLPATHFROMBUFFERID, (nint)bufferId, buffer) is not { } copied || copied < 0 || copied != length)
        {
            // The document changed between the two questions (renamed, closed): ask again at the next look.
            return null;
        }

        var chars = new char[copied];
        fixed (char* destination = chars)
        {
            if (copied > 0 && !ReadProcessMemory(process, buffer, destination, (nuint)(copied * 2), out _))
            {
                return null;
            }
        }

        return new string(chars);
    }

    public DateTimeOffset? StartTime() =>
        GetProcessTimes(process, out long creation, out _, out _, out _) ? DateTimeOffset.FromFileTime(creation).ToUniversalTime() : null;

    /// <returns>Null when Windows does not tell it.</returns>
    public string? CommandLine() => CommandLineOf(process);

    /// <param name="process">A handle that may ask for limited information.</param>
    /// <returns>Null when Windows does not tell it.</returns>
    internal static unsafe string? CommandLineOf(nint process)
    {
        // Longer than any command line Windows allows.
        var bytes = new byte[70_000];
        fixed (byte* pointer = bytes)
        {
            if (NtQueryInformationProcess(process, ProcessCommandLineInformation, pointer, bytes.Length, out _) != 0)
            {
                return null;
            }

            // The length in bytes, then a pointer to the characters, which are in here too.
            ushort length = *(ushort*)pointer;
            char* characters = *(char**)(pointer + nint.Size);
            return characters is null ? string.Empty : new string(characters, 0, length / 2);
        }
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        if (buffer != 0)
        {
            // Fails harmlessly when Notepad++ exited meanwhile: its memory went with it.
            VirtualFreeEx(process, buffer, 0, MEM_RELEASE);
            buffer = 0;
        }

        if (process != 0)
        {
            CloseHandle(process);
            process = 0;
        }
    }

    /// <returns>Null when it did not answer in time or Windows refused.</returns>
    private long? Send(uint message, nint wParam, nint lParam) =>
        SendMessageTimeout(Window, message, wParam, lParam, SMTO_ABORTIFHUNG, MessageTimeoutMs, out nint result) != 0 ? result : null;
}
