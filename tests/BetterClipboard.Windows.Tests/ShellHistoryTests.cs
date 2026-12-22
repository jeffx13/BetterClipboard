using System.Text;
using BetterClipboard.Core.Shells;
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
        Assert.Equal(commands[..3], ConsoleCommandHistory.Decode(ConsoleCommandHistory.Encode(commands)));
        Assert.Empty(ConsoleCommandHistory.Decode([]));
        Assert.Equal(["BC-TEST unterminated"], ConsoleCommandHistory.Decode(Encoding.UTF8.GetBytes("BC-TEST unterminated")));
    }

    [Fact]
    public void RunHelper_RefusesBadArguments()
    {
        using var output = new MemoryStream();
        Assert.Equal(ConsoleCommandHistory.ExitUsage, ConsoleCommandHistory.RunHelper([ConsoleCommandHistory.HelperSwitch], output));
        Assert.Equal(ConsoleCommandHistory.ExitUsage, ConsoleCommandHistory.RunHelper([ConsoleCommandHistory.HelperSwitch, "x"], output));
        Assert.Equal(ConsoleCommandHistory.ExitUsage, ConsoleCommandHistory.RunHelper([ConsoleCommandHistory.HelperSwitch, "0"], output));
        Assert.Equal(ConsoleCommandHistory.ExitUsage, ConsoleCommandHistory.RunHelper(["--other", "12"], output));
        Assert.Equal(0, output.Length);
    }
}
