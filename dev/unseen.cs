using System;
using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

/// <summary>
/// A desktop that Windows never shows. What starts there cannot flash up, gets no taskbar button and takes no keyboard. Load it with
/// Add-Type; the desktop goes with the last program on it.
/// </summary>
public static class UnseenDesktop
{
    private const uint GENERIC_ALL = 0x10000000, WS_OVERLAPPEDWINDOW = 0x00CF0000, WS_VISIBLE = 0x10000000, CREATE_UNICODE_ENVIRONMENT = 0x400;
    private const int STARTF_FORCEOFFFEEDBACK = 0x80;

    private static readonly string Name = "BetterClipboard-dev-" + Environment.ProcessId;
    private static readonly Lazy<bool> Made = new(Make);

    // Not in a static constructor: its thread would wait for the constructor, and the constructor for the thread.
    private static bool Make()
    {
        var ready = new TaskCompletionSource<bool>();
        new Thread(() =>
        {
            nint desktop = CreateDesktopW(Name, 0, 0, 0, GENERIC_ALL, 0);
            if (desktop == 0 || !SetThreadDesktop(desktop))
            {
                ready.SetException(new Win32Exception());
                return;
            }

            // The program a paste would go to. dev/ui/Native.cs finds it by this name.
            CreateWindowExW(0, "STATIC", "Another program", WS_OVERLAPPEDWINDOW | WS_VISIBLE, 100, 100, 800, 600, 0, 0, 0, 0);
            ready.SetResult(true);
            while (GetMessageW(out var message, 0, 0, 0) > 0)
            {
                DispatchMessageW(ref message);
            }
        }) { IsBackground = true }.Start();
        return ready.Task.GetAwaiter().GetResult();
    }

    /// <param name="environment">Variables on top of the caller's own.</param>
    public static Process Start(string file, string arguments, IDictionary environment)
    {
        _ = Made.Value;
        var all = Environment.GetEnvironmentVariables().Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value, StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry variable in environment)
        {
            all[(string)variable.Key] = variable.Value.ToString();
        }

        string block = string.Concat(all.OrderBy(v => v.Key, StringComparer.OrdinalIgnoreCase).Select(v => $"{v.Key}={v.Value}\0")) + "\0";
        var start = new StartupInfo { Size = Marshal.SizeOf<StartupInfo>(), Desktop = Name, Flags = STARTF_FORCEOFFFEEDBACK };
        if (!CreateProcessW(file, new StringBuilder($"\"{file}\" {arguments}"), 0, 0, false, CREATE_UNICODE_ENVIRONMENT, block, null, ref start, out var made))
        {
            throw new Win32Exception();
        }

        var process = Process.GetProcessById(made.ProcessId);
        _ = process.SafeHandle;
        CloseHandle(made.Thread);
        CloseHandle(made.Process);
        return process;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct StartupInfo
    {
        public int Size;
        public string Reserved, Desktop, Title;
        public int X, Y, Width, Height, Columns, Rows, Fill, Flags;
        public short Show, Reserved2;
        public nint Reserved3, Input, Output, Error;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo
    {
        public nint Process, Thread;
        public int ProcessId, ThreadId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Message
    {
        public nint Window;
        public uint Id;
        public nint WParam, LParam;
        public uint Time;
        public int X, Y;
        public uint Private;
    }

    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateDesktopW(string name, nint device, nint mode, int flags, uint access, nint security);
    [DllImport("user32", SetLastError = true)] private static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowExW(uint extended, string type, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint module, nint data);
    [DllImport("user32")] private static extern int GetMessageW(out Message message, nint window, uint first, uint last);
    [DllImport("user32")] private static extern nint DispatchMessageW(ref Message message);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool CreateProcessW(string file, StringBuilder line, nint process, nint thread, bool inherit, uint flags, string environment, string folder, ref StartupInfo start, out ProcessInfo made);
    [DllImport("kernel32")] private static extern bool CloseHandle(nint handle);
}
