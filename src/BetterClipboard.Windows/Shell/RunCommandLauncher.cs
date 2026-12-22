using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using BetterClipboard.Core.Localization;
using BetterClipboard.Windows.Interop;

namespace BetterClipboard.Windows.Shell;

public enum RunCommandOutcome
{
    Started = 0,

    Cancelled = 1,

    Failed = 2,
}

public sealed record RunCommandResult(RunCommandOutcome Outcome, int Win32Error)
{
    public static readonly RunCommandResult Started = new(RunCommandOutcome.Started, 0);

    public bool WithoutAdministrator { get; init; }

    /// <summary>Never repeats the command: it may hold a password typed into Win+R.</summary>
    public string Describe() => Outcome switch
    {
        RunCommandOutcome.Started => UiText.Translate("Started."),
        RunCommandOutcome.Cancelled => UiText.Translate("Cancelled at the administrator prompt."),
        _ => Win32Error switch
        {
            NativeMethods.ERROR_FILE_NOT_FOUND or NativeMethods.ERROR_PATH_NOT_FOUND => UiText.Translate("Windows cannot find it."),
            NativeMethods.ERROR_NO_ASSOCIATION => UiText.Translate("No app is set to open it."),
            NativeMethods.ERROR_ACCESS_DENIED => UiText.Translate("Access is denied."),
            _ => UiText.Format($"Windows could not run it (error {Win32Error})."),
        },
    };
}

public sealed record RunInvocation(string File, string? Arguments, string? WorkingDirectory);

/// <summary>
/// Runs a command as Win+R does. On a thread of its own, because it may load extensions of Explorer and waits for the administrator
/// prompt. What cannot run as administrator opens normally, as in Win+R.
/// </summary>
public static partial class RunCommandLauncher
{
    /// <param name="ownerWindow">The owner of the prompt; 0 for none.</param>
    public static Task<RunCommandResult> RunAsync(string command, bool asAdministrator, nint ownerWindow = 0) =>
        RunCoreAsync(Parse(command), asAdministrator, ownerWindow);

    /// <summary>What Explorer's menu goes by: the kind of file the command leads to. Not on the UI thread, because it asks the disk.</summary>
    /// <returns>Null when only running it tells.</returns>
    public static bool? CanRunAsAdministrator(string command) => CanRunAsAdministrator(Parse(command));

    internal static bool? CanRunAsAdministrator(RunInvocation invocation) => CanRunAsAdministrator(invocation.File, followShortcut: true);

    /// <summary>Its two ways to run are handed in, so that tests need no administrator prompt.</summary>
    internal static RunCommandResult Run(RunInvocation invocation, bool asAdministrator, Func<RunInvocation, bool?> canRunAsAdministrator, Func<bool, RunCommandResult> execute)
    {
        if (!asAdministrator)
        {
            return execute(false);
        }

        if (canRunAsAdministrator(invocation) != false)
        {
            var elevated = execute(true);
            if (elevated is not { Outcome: RunCommandOutcome.Failed, Win32Error: NativeMethods.ERROR_NO_ASSOCIATION })
            {
                return elevated;
            }
        }

        // Windows has no administrator mode for it: open it as Win+R's Ctrl+Shift+Enter does, normally.
        return execute(false) with { WithoutAdministrator = true };
    }

    private static Task<RunCommandResult> RunCoreAsync(RunInvocation invocation, bool asAdministrator, nint ownerWindow)
    {
        var completion = new TaskCompletionSource<RunCommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                // The decision reads the file system (a shortcut's target included), so it runs here too, off the UI thread.
                completion.SetResult(Run(invocation, asAdministrator, CanRunAsAdministrator, elevate => Execute(invocation, elevate, ownerWindow)));
            }
            catch (Exception ex)
            {
                completion.SetException(ex);
            }
        })
        {
            IsBackground = true,
            Name = "Run command",
        };

        // STA: shell extensions and DDE-based handlers that ShellExecuteEx may load expect a single-threaded apartment.
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    /// <summary>Reads the disk and the registry, never runs anything.</summary>
    public static RunInvocation Parse(string command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        if (command.AsSpan().IndexOfAny('\r', '\n') >= 0)
        {
            throw new ArgumentException("A Win+R command is a single line.", nameof(command));
        }

        var expanded = Environment.ExpandEnvironmentVariables(command.Trim());
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var defaultDirectory = string.IsNullOrEmpty(profile) ? null : profile;

        // Relative places count from the user's folder, as in the Run box, never from this app's own.
        var basePath = defaultDirectory ?? Environment.CurrentDirectory;
        if (IsUri(expanded))
        {
            return new RunInvocation(expanded, null, defaultDirectory);
        }

        if (TryEvaluateSystemCommand(expanded, out var program, out var arguments))
        {
            return new RunInvocation(program, arguments, WorkingDirectoryFor(FirstWord(expanded), program, defaultDirectory, basePath));
        }

        // A quoted program: everything inside the quotes, the rest is arguments.
        if (expanded[0] == '"')
        {
            int end = expanded.IndexOf('"', 1);
            if (end > 1)
            {
                var quoted = expanded[1..end];
                var file = Locate(quoted, basePath) ?? quoted;
                var rest = expanded[(end + 1)..].Trim();
                return new RunInvocation(file, rest.Length == 0 ? null : rest, WorkingDirectoryFor(quoted, file, defaultDirectory, basePath));
            }
        }

        // An unquoted path with spaces: the longest run of words that names something existing.
        var words = expanded.Split(' ');
        for (int count = words.Length; count >= 1; count--)
        {
            var candidate = string.Join(' ', words, 0, count);
            if (Locate(candidate, basePath) is { } file)
            {
                var rest = string.Join(' ', words, count, words.Length - count).Trim();
                return new RunInvocation(file, rest.Length == 0 ? null : rest, WorkingDirectoryFor(candidate, file, defaultDirectory, basePath));
            }
        }

        // As in the Run box: the first word is the file, which Windows looks up in PATH itself, the rest its arguments.
        int space = expanded.IndexOf(' ');
        var first = space < 0 ? expanded : expanded[..space];
        var tail = space < 0 ? string.Empty : expanded[(space + 1)..].Trim();
        return new RunInvocation(first, tail.Length == 0 ? null : tail, WorkingDirectoryFor(first, first, defaultDirectory, basePath));
    }

    /// <summary>
    /// Only these kinds: popular registry tweaks put other commands under the name "runas" for every file. A shortcut counts as
    /// what it points to, once.
    /// </summary>
    private static bool? CanRunAsAdministrator(string file, bool followShortcut)
    {
        // "Run as administrator" on a link would elevate the browser.
        if (IsUri(file))
        {
            return false;
        }

        try
        {
            // Every place that was found is a full path by now. Anything else Windows looks up itself, and not in this app's own
            // folder, where this would look.
            bool fullyQualified = Path.IsPathFullyQualified(file);

            // A folder's window cannot run elevated; Win+R's Ctrl+Shift+Enter opens it normally.
            if (fullyQualified && Directory.Exists(file))
            {
                return false;
            }

            bool exists = fullyQualified && File.Exists(file);
            var extension = Path.GetExtension(file);
            if (exists && followShortcut && extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase))
            {
                return ShellShortcut.ReadTarget(file) is { } target ? CanRunAsAdministrator(target, followShortcut: false) : null;
            }

            if (extension.Length == 0)
            {
                // A file without an extension has no app; a bare name is looked up in PATH when it runs.
                return exists ? false : null;
            }

            // A file that is gone (or is looked up on PATH) is still judged by its type: running it says "cannot find".
            return HasAdministratorMode(extension);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException or IOException or UnauthorizedAccessException)
        {
            // Characters no path may hold, or a location Windows refuses to describe: only running it tells.
            return null;
        }
    }

    private static unsafe bool HasAdministratorMode(string extension)
    {
        // Only asks whether there is one.
        uint length = 0;
        if (NativeMethods.AssocQueryString(0, NativeMethods.ASSOCSTR_COMMAND, extension, "runas", null, ref length) >= 0)
        {
            return true;
        }

        length = 0;
        return NativeMethods.AssocQueryString(0, NativeMethods.ASSOCSTR_DELEGATEEXECUTE, extension, "runas", null, ref length) >= 0;
    }

    private static unsafe RunCommandResult Execute(RunInvocation invocation, bool asAdministrator, nint ownerWindow)
    {
        fixed (char* file = invocation.File)
        fixed (char* arguments = invocation.Arguments)
        fixed (char* directory = invocation.WorkingDirectory)
        fixed (char* verb = asAdministrator ? "runas" : null)
        {
            var info = new NativeMethods.SHELLEXECUTEINFOW
            {
                cbSize = (uint)sizeof(NativeMethods.SHELLEXECUTEINFOW),

                // The Run box's own flags, and none of Windows' messages: the panel tells what went wrong.
                fMask = NativeMethods.SEE_MASK_NOASYNC | NativeMethods.SEE_MASK_DOENVSUBST | NativeMethods.SEE_MASK_FLAG_NO_UI
                    | NativeMethods.SEE_MASK_INVOKEIDLIST | NativeMethods.SEE_MASK_FLAG_LOG_USAGE,
                hwnd = ownerWindow,
                lpVerb = verb,
                lpFile = file,
                lpParameters = arguments,
                lpDirectory = directory,
                nShow = NativeMethods.SW_SHOWNORMAL,
            };

            if (NativeMethods.ShellExecuteEx(ref info))
            {
                return RunCommandResult.Started;
            }

            int error = Marshal.GetLastPInvokeError();
            return error == NativeMethods.ERROR_CANCELLED
                ? new RunCommandResult(RunCommandOutcome.Cancelled, error)
                : new RunCommandResult(RunCommandOutcome.Failed, error == 0 ? NativeMethods.ERROR_FILE_NOT_FOUND : error);
        }
    }

    private static bool TryEvaluateSystemCommand(string command, out string program, out string? arguments)
    {
        program = string.Empty;
        arguments = null;
        nint application = 0, commandLine = 0, parameters = 0;
        try
        {
            if (NativeMethods.SHEvaluateSystemCommandTemplate(command, out application, out commandLine, out parameters) < 0 || application == 0)
            {
                return false;
            }

            program = Marshal.PtrToStringUni(application) ?? string.Empty;
            var tail = parameters == 0 ? null : Marshal.PtrToStringUni(parameters)?.Trim();
            arguments = string.IsNullOrEmpty(tail) ? null : tail;
            return program.Length > 0;
        }
        finally
        {
            // All three are allocated by the shell with CoTaskMemAlloc; FreeCoTaskMem ignores 0.
            Marshal.FreeCoTaskMem(application);
            Marshal.FreeCoTaskMem(commandLine);
            Marshal.FreeCoTaskMem(parameters);
        }
    }

    /// <summary>Bare names are left to Windows' own search.</summary>
    /// <returns>The full path, or null.</returns>
    private static string? Locate(string candidate, string basePath)
    {
        if (!HasPathInfo(candidate))
        {
            return null;
        }

        // "D:" means the drive, not that drive's current folder (which is what a drive-relative path resolves to).
        if (candidate.Length == 2 && candidate[1] == ':' && char.IsAsciiLetter(candidate[0]))
        {
            candidate += "\\";
        }

        try
        {
            var full = Path.IsPathFullyQualified(candidate) ? candidate : Path.GetFullPath(candidate, basePath);
            if (File.Exists(full) || Directory.Exists(full))
            {
                return full;
            }

            return File.Exists(full + ".exe") ? full + ".exe" : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // Characters no path may hold (the words were not a location after all).
            return null;
        }
    }

    private static string? WorkingDirectoryFor(string typed, string resolved, string? defaultDirectory, string basePath)
    {
        if (!HasPathInfo(typed))
        {
            return defaultDirectory;
        }

        try
        {
            // A folder opens in itself; a file's working directory is its own folder.
            var full = Path.GetFullPath(resolved.Trim('"'), basePath);
            var directory = Directory.Exists(full) ? full : Path.GetDirectoryName(full);
            return string.IsNullOrEmpty(directory) ? defaultDirectory : directory;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return defaultDirectory;
        }
    }

    private static bool HasPathInfo(string text) => text is "." or ".." || text.AsSpan().IndexOfAny('\\', '/', ':') >= 0;

    private static string FirstWord(string command)
    {
        if (command.StartsWith('"'))
        {
            int end = command.IndexOf('"', 1);
            return end > 1 ? command[1..end] : command.Trim('"');
        }

        int space = command.IndexOf(' ');
        return space < 0 ? command : command[..space];
    }

    /// <summary>A scheme of at least two letters, because one letter is a drive.</summary>
    private static bool IsUri(string command) => !command.StartsWith(@"\\", StringComparison.Ordinal) && UriScheme().IsMatch(command);

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]+:", RegexOptions.CultureInvariant)]
    private static partial Regex UriScheme();
}
