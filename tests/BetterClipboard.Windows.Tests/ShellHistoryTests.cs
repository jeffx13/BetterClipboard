using System.Text;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Shells;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Imaging;
using BetterClipboard.Windows.Integrations;
using BetterClipboard.Windows.Shell;

namespace BetterClipboard.Windows.Tests;

public sealed class PowerShellHistorySourceTests : IDisposable
{
    private readonly TempDirectory temp = new();
    private string Folder => temp.Folder("PSReadLine");

    public void Dispose() => temp.Dispose();

    [Fact]
    public void ReadCommands_MergesHostsNewestFileFirst()
    {
        Write("Visual Studio Code Host_history.txt", "BC-TEST shared\r\nBC-TEST vscode only\r\n", DateTime.UtcNow.AddHours(-1));
        Write("ConsoleHost_history.txt", "BC-TEST old\r\nBC-TEST shared\r\nif (1) {`\nBC-TEST`\n}\r\nBC-TEST shared\r\n", DateTime.UtcNow);
        var source = new PowerShellHistorySource(Folder);

        Assert.True(source.HasHistory());
        var commands = source.ReadCommands();
        Assert.Equal(
            ["BC-TEST shared", "if (1) {\nBC-TEST\n}", "BC-TEST old", "BC-TEST vscode only"],
            commands.Select(c => c.Text));
        Assert.Equal([3, 1, 1, 1], commands.Select(c => c.Count));
        Assert.Equal(["PowerShell", "PowerShell", "PowerShell", "PowerShell in VS Code"], commands.Select(c => c.Source));
        Assert.All(commands, c => Assert.Equal(ShellKind.PowerShell, c.Shell));
        Assert.All(commands, c => Assert.Null(c.LastSeen));
    }

    [Fact]
    public void ReadCommands_ReadsAFileBeingWrittenAndSeesAppends()
    {
        var path = Write("ConsoleHost_history.txt", "BC-TEST first\r\n", DateTime.UtcNow);
        var source = new PowerShellHistorySource(Folder);
        using (var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete))
        {
            Assert.Equal(["BC-TEST first"], source.ReadCommands().Select(c => c.Text));
            var more = Encoding.UTF8.GetBytes("BC-TEST second\r\n");
            writer.Write(more, 0, more.Length);
        }

        Assert.Equal(["BC-TEST second", "BC-TEST first"], source.ReadCommands().Select(c => c.Text));
    }

    [Fact]
    public void ReadCommands_KnowsWhenTheNewestCommandWasTyped()
    {
        var typed = new DateTime(2026, 11, 10, 9, 30, 0, DateTimeKind.Utc);
        var vscode = Write("Visual Studio Code Host_history.txt", "BC-TEST vscode\r\n", typed);
        Write("ConsoleHost_history.txt", string.Empty, typed.AddHours(1));
        var source = new PowerShellHistorySource(Folder);
        Assert.Null(source.LastNewestCommandUtc);

        Assert.Equal(["BC-TEST vscode"], source.ReadCommands().Select(c => c.Text));
        Assert.Equal(new DateTimeOffset(typed), source.LastNewestCommandUtc);

        File.Delete(vscode);
        Assert.Empty(source.ReadCommands());
        Assert.Null(source.LastNewestCommandUtc);
    }

    [Fact]
    public void Absent_HasNoHistory()
    {
        var missing = new PowerShellHistorySource(Path.Combine(Folder, "missing"));
        Assert.False(missing.HasHistory());
        Assert.Empty(missing.ReadCommands());

        File.WriteAllText(Path.Combine(Folder, "not a history.txt"), "BC-TEST");
        var empty = new PowerShellHistorySource(Folder);
        Assert.False(empty.HasHistory());
        Assert.Empty(empty.ReadCommands());
    }

    [Fact]
    public void ResolveFolder_HonorsTheOverride()
    {
        var previous = Environment.GetEnvironmentVariable(PowerShellHistorySource.FolderVariable);
        try
        {
            Environment.SetEnvironmentVariable(PowerShellHistorySource.FolderVariable, Folder);
            Assert.Equal(Folder, PowerShellHistorySource.ResolveFolder());
            Environment.SetEnvironmentVariable(PowerShellHistorySource.FolderVariable, null);
            Assert.EndsWith(@"Microsoft\Windows\PowerShell\PSReadLine", PowerShellHistorySource.ResolveFolder(), StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Environment.SetEnvironmentVariable(PowerShellHistorySource.FolderVariable, previous);
        }
    }

    private string Write(string name, string content, DateTime lastWriteUtc)
    {
        var path = Path.Combine(Folder, name);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        File.SetLastWriteTimeUtc(path, lastWriteUtc);
        return path;
    }
}

/// <summary>Attaching itself is never run here: it would take the test process off its own console.</summary>
public sealed class ConsoleCommandHistoryTests
{
    [Fact]
    public void EncodeDecode_RoundTrips()
    {
        string[] commands = ["echo BC-TEST", "dir \"C:\\BC TEST\"", "echo BC-TEST שלום", " "];
        var encoded = ConsoleCommandHistory.Encode(commands);
        Assert.Equal(commands[..3], ConsoleCommandHistory.Decode(encoded));
        Assert.Equal(commands[..1], ConsoleCommandHistory.Decode(encoded.AsSpan(0, 1 + commands[0].Length)));
        Assert.Equal([], ConsoleCommandHistory.Decode(ConsoleCommandHistory.Encode([])));

        // It ended before it had read the window.
        Assert.Null(ConsoleCommandHistory.Decode([]));
    }

    [Fact]
    public void RunHelper_RefusesBadArguments()
    {
        Assert.All<string[]>(
            [[ConsoleCommandHistory.HelperSwitch, "12"], [ConsoleCommandHistory.HelperSwitch, "x", "pipe"], [ConsoleCommandHistory.HelperSwitch, "0", "pipe"], ["--other", "12", "pipe"]],
            args => Assert.Equal(2, ConsoleCommandHistory.RunHelper(args)));
    }
}

public sealed class CmdHistorySourceTests
{
    /// <summary>The text itself has to go, not only its place in the tab.</summary>
    [Fact]
    public async Task ForgettingACommand_TakesItOffTheKeptList()
    {
        using var temp = new TempDirectory();
        await using var history = new ClipHistoryService(temp.OpenStore(), new ClipboardPictures(), () => new CaptureRules { Retention = RetentionPolicy.Unlimited });
        history.Start();
        var now = DateTimeOffset.UtcNow;
        await history.SetStateValueAsync(CmdHistory.KeptStateName, CmdHistory.FormatKept([new("BC-TEST secret", 1, now), new("BC-TEST dir", 2, now)]));
        await using var source = new CmdHistorySource(history, isPaused: () => true, helperPath: "none.exe");

        await history.ForgetTextAsync("  BC-TEST secret", "Cmd");
        await Wait.UntilAsync(async () => CmdHistory.ParseKept(await history.GetStateValueAsync(CmdHistory.KeptStateName)).Count == 1);
        Assert.DoesNotContain("secret", await history.GetStateValueAsync(CmdHistory.KeptStateName));
    }
}
