using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Security.Principal;
using System.Text;
using BetterClipboard.Core;
using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Settings;

namespace BetterClipboard.Cli;

internal static class Program
{
    private static readonly TimeSpan QuickConnect = TimeSpan.FromMilliseconds(800);

    /// <summary>For an app that has to start and open its history first.</summary>
    private static readonly TimeSpan StartupConnect = TimeSpan.FromSeconds(20);

    private static TextWriter stdout = Console.Out;
    private static TextWriter stderr = Console.Error;

    private static async Task<int> Main(string[] args)
    {
        // Scripts read the output, so it is English whatever the language of Windows.
        UiText.Language = UiText.EnglishTag;
        (stdout, stderr) = ConsoleText.CreateWriters();
        var invocation = CliArguments.Parse(args, DateTimeOffset.Now);
        try
        {
            return await RunAsync(invocation).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return 130;
        }
        catch (Exception ex)
        {
            return await FailAsync(invocation, CliResponse.Fail(CliErrorCodes.Internal, ex.Message)).ConfigureAwait(false);
        }
        finally
        {
            await stdout.FlushAsync().ConfigureAwait(false);
            await stderr.FlushAsync().ConfigureAwait(false);
        }
    }

    private static async Task<int> RunAsync(CliInvocation invocation)
    {
        if (invocation.Error is { } error)
        {
            return await FailAsync(invocation, CliResponse.Fail(CliErrorCodes.BadRequest, error)).ConfigureAwait(false);
        }

        if (invocation.ShowHelp || invocation.ShowVersion)
        {
            await stdout.WriteAsync(invocation.ShowHelp ? CliArguments.Help(invocation.HelpTopic) : $"bclip {Version}\n").ConfigureAwait(false);
            return CliExitCodes.Ok;
        }

        // A settings file that cannot be read says nothing; whether the pipe is there decides then.
        var paths = AppPaths.ResolveDefault();
        if (SettingsStore.TryReadSnapshot(paths.SettingsPath) is { EnableCommandLine: false })
        {
            return await EmitAsync(invocation, Unavailable("Command-line access is off. Turn it on in BetterClipboard's Settings › Privacy."), CancellationToken.None).ConfigureAwait(false);
        }

        var request = invocation.Request!;
        if (invocation.ReadStdin)
        {
            if (!Console.IsInputRedirected)
            {
                return await FailAsync(invocation, CliResponse.Fail(CliErrorCodes.BadRequest, "put needs text: pass it as an argument or pipe it in (echo hello | bclip put).")).ConfigureAwait(false);
            }

            request = request with { Text = ConsoleText.TrimOneTrailingNewline(await ConsoleText.ReadStdinAsync().ConfigureAwait(false)) };
        }

        if (request.Command is CliCommands.Export or CliCommands.Import)
        {
            var (password, problem) = await ReadPasswordAsync(invocation.PasswordFromStdin, confirm: request.Command == CliCommands.Export).ConfigureAwait(false);
            if (problem is not null)
            {
                return await FailAsync(invocation, CliResponse.Fail(CliErrorCodes.BadRequest, problem)).ConfigureAwait(false);
            }

            request = request with { Path = Path.GetFullPath(request.Path!), Password = password };
        }

        using var cancel = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            // The app sees the pipe close and stops too.
            e.Cancel = true;
            cancel.Cancel();
        };
        return await EmitAsync(invocation, await SendAsync(request, cancel.Token).ConfigureAwait(false), cancel.Token).ConfigureAwait(false);
    }

    private static async Task<int> FailAsync(CliInvocation invocation, CliResponse response)
    {
        await (invocation.Json
            ? stdout.WriteLineAsync(CliJson.Serialize(response, indented: true))
            : stderr.WriteLineAsync($"bclip: {response.Error}")).ConfigureAwait(false);
        return CliExitCodes.For(response);
    }

    private static CliResponse Unavailable(string message) => CliResponse.Fail(CliErrorCodes.Unavailable, message);

    private static async Task<(string? Password, string? Problem)> ReadPasswordAsync(bool fromStdin, bool confirm)
    {
        string? password;
        if (fromStdin)
        {
            if (!Console.IsInputRedirected)
            {
                return (null, "--password-stdin needs the password piped in (echo ... | bclip export FILE --password-stdin).");
            }

            password = (await ConsoleText.ReadStdinAsync().ConfigureAwait(false)).Split('\n')[0].TrimEnd('\r');
        }
        else if (Console.IsInputRedirected)
        {
            return (null, "the password is read from standard input only with --password-stdin; run bclip in a terminal to type it at a prompt.");
        }
        else
        {
            password = await PromptHiddenAsync("Password: ").ConfigureAwait(false);
            if (confirm && password.Length > 0 && password != await PromptHiddenAsync("Password again: ").ConfigureAwait(false))
            {
                return (null, "the two passwords differ.");
            }
        }

        return password.Length == 0 ? (null, "a password is needed.") : (password, null);
    }

    private static async Task<string> PromptHiddenAsync(string prompt)
    {
        await stderr.WriteAsync(prompt).ConfigureAwait(false);
        await stderr.FlushAsync().ConfigureAwait(false);
        var typed = new StringBuilder();
        for (var key = Console.ReadKey(intercept: true); key.Key != ConsoleKey.Enter; key = Console.ReadKey(intercept: true))
        {
            if (key.Key == ConsoleKey.Escape)
            {
                typed.Clear();
                break;
            }

            if (key.Key == ConsoleKey.Backspace && typed.Length > 0)
            {
                typed.Length--;
            }
            else if (!char.IsControl(key.KeyChar))
            {
                typed.Append(key.KeyChar);
            }
        }

        await stderr.WriteLineAsync().ConfigureAwait(false);
        return typed.ToString();
    }

    /// <summary>Asks the app, and starts it in the background when it is not running.</summary>
    private static async Task<CliResponse> SendAsync(CliRequest request, CancellationToken cancellationToken)
    {
        var paths = AppPaths.ResolveDefault();
        using var identity = WindowsIdentity.GetCurrent();
        using var self = Process.GetCurrentProcess();
        var pipeName = CliEndpoint.PipeName(identity.User!.Value, self.SessionId, paths.InstanceScope);
        try
        {
            try
            {
                return await CliClient.SendAsync(pipeName, request, QuickConnect, cancellationToken).ConfigureAwait(false);
            }
            catch (TimeoutException) when (IsRunning(paths.InstanceName) ? IsSwitchedOn(paths) : TryStartApp())
            {
                // Just starting, perhaps for another bclip, or busy with several.
                return await CliClient.SendAsync(pipeName, request, StartupConnect, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (TimeoutException)
        {
            return Unavailable(!IsRunning(paths.InstanceName) ? "BetterClipboard is not running and could not be started. Start it, then try again."
                : IsSwitchedOn(paths) ? "BetterClipboard is running but does not answer. If Settings › Privacy does not say why, start it again."
                : "BetterClipboard is running but does not accept bclip. Turn it on in Settings › Privacy.");
        }
        catch (CliPipeOwnerException ex)
        {
            return Unavailable(ex.Message);
        }
        catch (UnauthorizedAccessException)
        {
            return Unavailable("Windows denied access to BetterClipboard. Is it running as administrator? Start it normally.");
        }
    }

    private static async Task<int> EmitAsync(CliInvocation invocation, CliResponse response, CancellationToken cancellationToken)
    {
        var command = invocation.Request!.Command;
        string? remark = CliOutput.Remark(command, response);
        bool showSizes = invocation.Request.Sort == "size";
        if (response.Ok && invocation.OutputFile is { } file)
        {
            if (command == CliCommands.Wait && response.Item is { Kind: "image" } image)
            {
                response = await SendAsync(new CliRequest { Command = CliCommands.Get, Id = image.Id, Format = "png" }, cancellationToken).ConfigureAwait(false);
                command = CliCommands.Get;
            }

            if (response.Ok)
            {
                var bytes = response.Content?.DataBase64 is { } base64
                    ? Convert.FromBase64String(base64)
                    : Encoding.UTF8.GetBytes(CliOutput.Render(command, response, DateTimeOffset.Now, showSizes));
                await File.WriteAllBytesAsync(file, bytes, cancellationToken).ConfigureAwait(false);
                response = response with
                {
                    Content = response.Content is null ? null : response.Content with { DataBase64 = null },
                    Message = $"Saved {bytes.Length} bytes to {Path.GetFullPath(file)}. {remark}".TrimEnd(),
                };
                if (!invocation.Json)
                {
                    await stderr.WriteLineAsync(response.Message).ConfigureAwait(false);
                    return CliExitCodes.Ok;
                }
            }
        }

        if (!response.Ok)
        {
            return await FailAsync(invocation, response).ConfigureAwait(false);
        }

        // Never a picture's bytes in a terminal or in what an AI agent reads.
        if (response.Content is { DataBase64: not null } picture)
        {
            string how = $"item {response.Item?.Id} is an image. Save it with -o FILE.png";
            if (!invocation.Json)
            {
                return await FailAsync(invocation, CliResponse.Fail(CliErrorCodes.BadRequest, how)).ConfigureAwait(false);
            }

            response = response with { Content = picture with { DataBase64 = null }, Message = how };
        }
        else if (command == CliCommands.Wait && response.Item is { Kind: "image" } waited)
        {
            remark = $"item {waited.Id} is an image. Save it with: bclip get {waited.Id} -o FILE.png";
            response = response with { Message = remark };
        }

        if (invocation.Json)
        {
            await stdout.WriteLineAsync(CliJson.Serialize(response, indented: true)).ConfigureAwait(false);
            return CliExitCodes.Ok;
        }

        var text = CliOutput.Render(command, response, DateTimeOffset.Now, showSizes);
        await stdout.WriteAsync(text).ConfigureAwait(false);

        // Content is printed exactly as it is; only a terminal gets a line end after it.
        if (!Console.IsOutputRedirected && text.Length > 0 && !text.EndsWith('\n'))
        {
            await stdout.WriteLineAsync().ConfigureAwait(false);
        }

        // Not into the display of a program that the output is piped to.
        if (remark is not null && (!Console.IsOutputRedirected || Console.IsErrorRedirected))
        {
            await stdout.FlushAsync().ConfigureAwait(false);
            await stderr.WriteLineAsync($"bclip: {remark}").ConfigureAwait(false);
        }

        return CliExitCodes.Ok;
    }

    private static bool IsSwitchedOn(AppPaths paths) => SettingsStore.TryReadSnapshot(paths.SettingsPath) is { EnableCommandLine: true };

    private static bool IsRunning(string instanceName)
    {
        using var mutex = Mutex.TryOpenExisting($@"Local\{instanceName}.Instance", out var found) ? found : null;
        return mutex is not null;
    }

    private static bool TryStartApp()
    {
        try
        {
            // Through the shell: else the app would inherit bclip's output, and "bclip status | grep" would wait until the app ends.
            using var app = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "BetterClipboard.exe"), "--background") { UseShellExecute = true });
            return app is not null;
        }
        catch (Win32Exception)
        {
            return false;
        }
    }

    private static string Version =>
        typeof(Program).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";
}

/// <summary>
/// A terminal gets UTF-16, which shows every character and leaves the code page of the user's shell alone. Pipes and files get
/// UTF-8 without a byte order mark.
/// </summary>
internal static class ConsoleText
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    public static (TextWriter Out, TextWriter Error) CreateWriters()
    {
        if (!Console.IsOutputRedirected || !Console.IsErrorRedirected)
        {
            try
            {
                Console.OutputEncoding = Encoding.Unicode;
            }
            catch (IOException)
            {
                // No console after all.
            }
        }

        return (
            Console.IsOutputRedirected ? new StreamWriter(Console.OpenStandardOutput(), Utf8) : Console.Out,
            Console.IsErrorRedirected ? new StreamWriter(Console.OpenStandardError(), Utf8) { AutoFlush = true } : Console.Error);
    }

    /// <summary>UTF-8, or what a byte order mark says.</summary>
    public static async Task<string> ReadStdinAsync()
    {
        using var reader = new StreamReader(Console.OpenStandardInput(), Utf8, detectEncodingFromByteOrderMarks: true);
        return await reader.ReadToEndAsync().ConfigureAwait(false);
    }

    /// <summary><c>echo text | bclip put</c> copies "text", without the line end.</summary>
    public static string TrimOneTrailingNewline(string text) =>
        text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text.EndsWith('\n') ? text[..^1] : text;
}
