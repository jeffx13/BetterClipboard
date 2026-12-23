using System.Globalization;
using System.IO.Pipes;
using System.Text;
using BetterClipboard.Windows.Interop;

namespace BetterClipboard.Windows.Shell;

/// <summary>
/// Reads the last commands of a console window, the only history cmd has. A process attached to a console dies with it when the
/// user closes the window, so a second BetterClipboard.exe does this.
/// </summary>
public static class ConsoleCommandHistory
{
    public const string HelperSwitch = "--read-console-history";

    public const string CmdExeName = "cmd.exe";

    private const byte WasRead = 1;

    /// <param name="args">The switch, the process of the console window, and the pipe that takes the answer.</param>
    /// <returns>The exit code: 2 for wrong arguments.</returns>
    public static int RunHelper(IReadOnlyList<string> args)
    {
        if (args.Count != 3 || args[0] != HelperSwitch
            || !uint.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out var processId) || processId == 0)
        {
            return 2;
        }

        // Before attaching: closing the console window ends this process, and the other side should notice at once.
        using var answer = new NamedPipeClientStream(".", args[2], PipeDirection.Out, PipeOptions.CurrentUserOnly);
        answer.Connect(TimeSpan.FromSeconds(1));
        if (ReadAttached(processId, CmdExeName) is { } commands)
        {
            answer.Write(Encode(commands));
        }

        return 0;
    }

    /// <returns>Oldest first; null when it could not be attached.</returns>
    private static IReadOnlyList<string>? ReadAttached(uint processId, string exeName)
    {
        // A process has one console at most, and tests run with one.
        NativeMethods.FreeConsole();
        if (!NativeMethods.AttachConsole(processId))
        {
            return null;
        }

        try
        {
            // Ctrl+C typed into that window while attached would otherwise end the helper mid-read.
            NativeMethods.SetConsoleCtrlHandler(0, true);
            return Read(exeName);
        }
        finally
        {
            NativeMethods.FreeConsole();
        }
    }

    public static byte[] Encode(IReadOnlyList<string> commands)
    {
        using var buffer = new MemoryStream();
        buffer.WriteByte(WasRead);
        foreach (var command in commands)
        {
            // A NUL inside a command cannot come from the console (it ends the command there); drop it defensively.
            var bytes = Encoding.UTF8.GetBytes(command.Replace("\0", string.Empty, StringComparison.Ordinal));
            buffer.Write(bytes, 0, bytes.Length);
            buffer.WriteByte(0);
        }

        return buffer.ToArray();
    }

    /// <returns>Null when the helper could not read the window.</returns>
    public static IReadOnlyList<string>? Decode(ReadOnlySpan<byte> output)
    {
        if (output is not [WasRead, ..])
        {
            return null;
        }

        output = output[1..];
        var commands = new List<string>();
        while (!output.IsEmpty)
        {
            int end = output.IndexOf((byte)0);
            var item = end < 0 ? output : output[..end];
            var text = Encoding.UTF8.GetString(item);
            if (!string.IsNullOrWhiteSpace(text))
            {
                commands.Add(text);
            }

            output = end < 0 ? [] : output[(end + 1)..];
        }

        return commands;
    }

    /// <returns>Oldest first.</returns>
    private static unsafe List<string> Read(string exeName)
    {
        fixed (char* name = exeName)
        {
            // A command may be added between the two calls, which makes the second one fail.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                uint length = NativeMethods.GetConsoleCommandHistoryLength(name);
                if (length == 0)
                {
                    return [];
                }

                var buffer = new byte[length + 4096];
                uint copied;
                fixed (byte* data = buffer)
                {
                    copied = NativeMethods.GetConsoleCommandHistory(data, (uint)buffer.Length, name);
                }

                if (copied == 0)
                {
                    continue;
                }

                var text = Encoding.Unicode.GetString(buffer, 0, (int)Math.Min(copied, (uint)buffer.Length) & ~1);
                return text.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToList();
            }

            return [];
        }
    }
}
