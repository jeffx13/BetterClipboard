using System.Diagnostics;
using BetterClipboard.Core.Model;
using static BetterClipboard.Windows.Interop.NativeMethods;

namespace BetterClipboard.Windows.Clipboard;

/// <param name="Path">Null when Windows does not tell the file.</param>
public readonly record struct SourceProcess(string Name, string? Path);

/// <summary>Which program a window belongs to. For one thread.</summary>
public sealed class SourceAppResolver
{
    private static readonly HashSet<string> GenericDescriptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "Electron", "Chromium", "Node.js", "Python", "OpenJDK Platform binary", "Java(TM) Platform SE binary",
        "Application Frame Host", "Microsoft Edge WebView2",
    };

    private readonly Dictionary<string, string> displayNames = new(StringComparer.OrdinalIgnoreCase);
    private (nint Window, uint ProcessId, SourceProcess? Process) last;

    /// <returns>Null when the window or its process is gone.</returns>
    public SourceProcess? ProcessOf(nint window)
    {
        if (GetWindowThreadProcessId(window, out uint processId) == 0)
        {
            return null;
        }

        // Remembered, because Windows takes up to 50 ms for the answer on a busy PC, and the next copy may already be on its way.
        if (last.Window != window || last.ProcessId != processId)
        {
            last = (window, processId, FindProcess(processId));
        }

        return last.Process;
    }

    /// <summary>
    /// For a copy without an owner window: the window in front, unless that is BetterClipboard, whose own copies always have an
    /// owner.
    /// </summary>
    /// <returns>Null when nobody can tell.</returns>
    public SourceProcess? ForegroundGuess(nint foregroundWindow)
    {
        GetWindowThreadProcessId(foregroundWindow, out uint processId);
        return processId == (uint)Environment.ProcessId ? null : ProcessOf(foregroundWindow);
    }

    /// <summary>Slow for a program seen for the first time: its name is read from its file.</summary>
    public SourceAppInfo Describe(SourceProcess process)
    {
        if (process.Path is not { } path)
        {
            return new(process.Name, null, process.Name);
        }

        if (!displayNames.TryGetValue(path, out var name))
        {
            displayNames[path] = name = ReadDisplayName(path) ?? process.Name;
        }

        return new(process.Name, path, name);
    }

    /// <returns>Null when the process is gone.</returns>
    private static SourceProcess? FindProcess(uint processId)
    {
        if (TryGetImagePath(processId) is { } path)
        {
            return new(Path.GetFileNameWithoutExtension(path), path);
        }

        try
        {
            using var process = Process.GetProcessById((int)processId);
            return new(process.ProcessName, null);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <returns>Null when access is denied or the process is gone.</returns>
    internal static string? TryGetImagePath(uint processId)
    {
        nint process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process == 0)
        {
            return null;
        }

        try
        {
            // 1024 chars covers long-path-aware image paths in practice; longer ones fail and fall back to the name.
            Span<char> buffer = stackalloc char[1024];
            uint size = (uint)buffer.Length;
            bool ok;
            unsafe
            {
                fixed (char* pointer = buffer)
                {
                    ok = QueryFullProcessImageName(process, 0, pointer, ref size);
                }
            }

            return ok ? new string(buffer[..(int)size]) : null;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static string? ReadDisplayName(string path)
    {
        try
        {
            var info = FileVersionInfo.GetVersionInfo(path);
            return ChooseDisplayName(info.FileDescription, info.ProductName, Path.GetFileName(path));
        }
        catch (FileNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Some programs, like Snipping Tool, describe themselves with their file name and carry the real one as the product.</summary>
    /// <returns>Null when neither is a name.</returns>
    internal static string? ChooseDisplayName(string? fileDescription, string? productName, string fileName)
    {
        foreach (var candidate in new[] { fileDescription, productName })
        {
            var name = candidate?.Trim();
            if (!string.IsNullOrEmpty(name) && !GenericDescriptions.Contains(name) && !name.Equals(fileName, StringComparison.OrdinalIgnoreCase))
            {
                return name;
            }
        }

        return null;
    }
}
