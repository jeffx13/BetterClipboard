using System.ComponentModel;
using System.Runtime.InteropServices;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Shell;

/// <summary>A process started without the busy pointer <see cref="System.Diagnostics.Process"/> brings, and without inherited handles.</summary>
public sealed class QuietProcess : IDisposable
{
    private nint handle;

    private QuietProcess(nint handle) => this.handle = handle;

    public static QuietProcess Start(string executablePath, string arguments, string workingDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(executablePath);
        ArgumentException.ThrowIfNullOrEmpty(workingDirectory);

        // CreateProcessW may write into its command line.
        char[] commandLine = $"\"{executablePath}\" {arguments}\0".ToCharArray();
        var startup = new STARTUPINFOW { cb = (uint)Marshal.SizeOf<STARTUPINFOW>(), dwFlags = STARTF_FORCEOFFFEEDBACK };
        PROCESS_INFORMATION started;
        unsafe
        {
            fixed (char* line = commandLine)
            {
                if (!CreateProcess(executablePath, line, 0, 0, bInheritHandles: false, 0, 0, workingDirectory, ref startup, out started))
                {
                    throw new Win32Exception(Marshal.GetLastPInvokeError(), $"Starting {Path.GetFileName(executablePath)} failed.");
                }
            }
        }

        CloseHandle(started.hThread);
        return new QuietProcess(started.hProcess);
    }

    public void Kill() => TerminateProcess(handle, 0);

    public void Dispose()
    {
        if (Interlocked.Exchange(ref handle, 0) is not 0 and var open)
        {
            CloseHandle(open);
        }
    }
}
