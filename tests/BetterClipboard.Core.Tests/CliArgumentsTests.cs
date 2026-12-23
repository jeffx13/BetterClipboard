using BetterClipboard.Core.Cli;

namespace BetterClipboard.Core.Tests;

public sealed class CliArgumentsTests
{
    private static readonly DateTimeOffset Now = new(2026, 9, 25, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Help_Variants()
    {
        Assert.True(Parse().ShowHelp);
        Assert.True(Parse("help").ShowHelp);
        Assert.Equal(CliCommands.Grep, Parse("help", "grep").HelpTopic);
        Assert.Equal(CliCommands.Get, Parse("get", "--help").HelpTopic);
        Assert.True(Parse("--version").ShowVersion);
        Assert.Contains("bclip grep", CliArguments.Help(CliCommands.Grep), StringComparison.Ordinal);
        Assert.Contains("Exit codes", CliArguments.Help(null), StringComparison.Ordinal);
    }

    [Fact]
    public void Help_EveryCommandHasATopic()
    {
        string[] commands =
        [
            CliCommands.List, CliCommands.Search, CliCommands.Grep, CliCommands.Get, CliCommands.Copy, CliCommands.Put,
            CliCommands.Pin, CliCommands.Unpin, CliCommands.Delete, CliCommands.Forget, CliCommands.Wait, CliCommands.Status,
            CliCommands.Prompts, CliCommands.Prompt, CliCommands.Export, CliCommands.Import,
            CliCommands.Title, CliCommands.Groups, CliCommands.Group, CliCommands.Ungroup,
        ];
        foreach (var command in commands)
        {
            var help = CliArguments.Help(command);
            Assert.Contains($"bclip {command}", help, StringComparison.Ordinal);
            Assert.DoesNotContain("Usage: bclip <command>", help, StringComparison.Ordinal); // not the overview
            Assert.EndsWith("\n", help, StringComparison.Ordinal);
        }

        Assert.EndsWith("4 other error.\n", CliArguments.Help(null), StringComparison.Ordinal);
    }

    [Fact]
    public void List_WithOptions()
    {
        var invocation = Parse("ls", "-n", "5", "--filter=pinned", "--json", "--offset", "10");
        Assert.Null(invocation.Error);
        Assert.Equal(CliCommands.List, invocation.Request!.Command);
        Assert.Equal(5, invocation.Request.Limit);
        Assert.Equal(10, invocation.Request.Offset);
        Assert.Equal("pinned", invocation.Request.Filter);
        Assert.True(invocation.Json);
    }

    [Fact]
    public void Search_And_Grep()
    {
        Assert.Equal("invoice 2026", Parse("search", "invoice", "2026").Request!.Query);
        var grep = Parse("grep", "-i", "err(or)?", "--full");
        Assert.Equal("err(or)?", grep.Request!.Query);
        Assert.True(grep.Request.IgnoreCase);
        Assert.True(grep.Request.Full);
        Assert.Equal("-v", Parse("grep", "--", "-v").Request!.Query);
        Assert.NotNull(Parse("grep", "two", "patterns").Error);
        Assert.NotNull(Parse("grep").Error);
        Assert.NotNull(Parse("search").Error);
    }

    [Fact]
    public void Get_Targets()
    {
        Assert.Null(Parse("get").Request!.Id);
        Assert.Equal(42, Parse("cat", "42").Request!.Id);
        Assert.Equal(2, Parse("get", "-r", "2").Request!.Recent);
        Assert.NotNull(Parse("get", "42", "--recent", "2").Error);
        Assert.NotNull(Parse("get", "abc").Error);
        Assert.NotNull(Parse("get", "0").Error);
        Assert.NotNull(Parse("get", "1", "2").Error);
        var saved = Parse("get", "7", "-o", "shot.png", "--format", "png");
        Assert.Equal("shot.png", saved.OutputFile);
        Assert.Equal("png", saved.Request!.Format);
    }

    [Fact]
    public void Forget_Targets()
    {
        var byId = Parse("forget", "12");
        Assert.Equal((CliCommands.Forget, (long?)12), (byId.Request!.Command, byId.Request.Id));
        Assert.Equal(1, Parse("forget", "-r", "1", "--json").Request!.Recent);
        Assert.Null(Parse("forget").Request!.Id);
        Assert.NotNull(Parse("forget", "1", "2").Error);
        Assert.NotNull(Parse("forget", "secret").Error);
    }

    [Fact]
    public void Put_TextOrStdin()
    {
        var words = Parse("put", "hello", "world");
        Assert.Equal("hello world", words.Request!.Text);
        Assert.False(words.ReadStdin);
        Assert.True(Parse("put").ReadStdin);
        Assert.True(Parse("put", "-").ReadStdin);
    }

    [Fact]
    public void Since_RelativeAndAbsolute()
    {
        Assert.Equal(Now.AddMinutes(-10), Parse("list", "--since", "10m").Request!.Since);
        Assert.Equal(Now.AddHours(-1.5), Parse("list", "-s", "1.5h").Request!.Since);
        Assert.Equal(Now.AddDays(-14), Parse("list", "-s", "2w").Request!.Since);
        Assert.Equal(new DateTimeOffset(2026, 9, 25, 8, 0, 0, TimeSpan.Zero), Parse("list", "-s", "2026-09-25T08:00Z").Request!.Since);
        Assert.Equal(DateTimeOffset.MinValue, Parse("list", "-s", "999999999999d").Request!.Since);
        Assert.NotNull(Parse("list", "--since", "yesterday-ish").Error);
    }

    [Fact]
    public void Errors_AreReported()
    {
        Assert.NotNull(Parse("frobnicate").Error);
        Assert.NotNull(Parse("list", "--bogus").Error);
        Assert.NotNull(Parse("list", "-n").Error);
        Assert.NotNull(Parse("list", "-n", "0").Error);
        Assert.NotNull(Parse("list", "-f", "videos").Error);
        Assert.Equal("sharex", Parse("list", "-f", "ShareX").Request!.Filter);
        Assert.Equal("everything", Parse("list", "-f", "Everything").Request!.Filter);
        Assert.All(CliCommandProcessor.FilterNames.Split(", "), name => Assert.Null(Parse("list", "-f", name).Error));
        Assert.NotNull(Parse("status", "extra").Error);
        Assert.Equal(3, Parse("wait", "-t", "3").Request!.TimeoutSeconds);
    }

    [Fact]
    public void Delete_SeveralIds_AndSort()
    {
        Assert.Equal([812L, 640L, 77L], Parse("rm", "812", "640", "77").Request!.Ids!);
        Assert.Equal([5L], Parse("delete", "5").Request!.Ids!);
        Assert.Null(Parse("delete", "-r", "1").Request!.Ids);

        Assert.NotNull(Parse("delete", "1", "x").Error);
        Assert.NotNull(Parse("delete", "1", "0").Error);
        Assert.NotNull(Parse("delete", "1", "2", "-r", "1").Error);
        Assert.NotNull(Parse("pin", "1", "2").Error);

        Assert.Equal("size", Parse("list", "--sort", "size").Request!.Sort);
        Assert.Equal("size", Parse("list", "--sort=Largest").Request!.Sort);
        Assert.Equal("recent", Parse("search", "report", "--sort", " recent ").Request!.Sort);
        Assert.Null(Parse("list").Request!.Sort);
        Assert.Contains("Unknown sort", Parse("list", "--sort", "alphabetical").Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Options_OnlyThoseOfTheCommand()
    {
        var refused = Parse("delete", "-r", "1", "-f", "links");
        Assert.Null(refused.Request);
        Assert.StartsWith("delete has no option -f, only --recent, --json", refused.Error, StringComparison.Ordinal);
        Assert.NotNull(Parse("list", "--recent", "5").Error);
        Assert.NotNull(Parse("get", "5", "--full").Error);
        Assert.StartsWith("put has no option -v, only --json", Parse("put", "-v").Error, StringComparison.Ordinal);
        Assert.Equal("-v", Parse("put", "--", "-v").Request!.Text);
        Assert.Equal("Option --full takes no value.", Parse("list", "--full=no").Error);
        Assert.Equal("report.txt", Parse("list", "-o", "report.txt").OutputFile);
    }

    [Theory]
    [InlineData("frobnicate", "--json")]
    [InlineData("list", "--bogus", "--json")]
    [InlineData("list", "-n", "many", "--json")]
    [InlineData("--json")]
    public void Mistakes_AreAnsweredAsJsonToo(params string[] args)
    {
        var invocation = Parse(args);
        Assert.NotNull(invocation.Error);
        Assert.True(invocation.Json);
        Assert.False(Parse("grep", "--bogus", "--", "--json").Json);
    }

    [Fact]
    public void Groups_AndTitles()
    {
        Assert.Equal("Work", Parse("search", "tax", "-g", "Work").Request!.Group);
        Assert.Equal((1, 2), (Parse("search", "tax").Request!.ProtocolVersion, Parse("search", "tax", "-g", "Work").Request!.ProtocolVersion));
        Assert.Equal(CliCommands.Groups, Parse("groups").Request!.Command);

        var group = Parse("group", "To read", "812", "640").Request!;
        Assert.Equal((CliCommands.Group, "To read"), (group.Command, group.Group));
        Assert.Equal([812L, 640L], group.Ids!);
        Assert.Equal(1, Parse("ungroup", "2026", "-r", "1").Request!.Recent);
        Assert.NotNull(Parse("group").Error);
        Assert.NotNull(Parse("group", "Work", "tax").Error);
        Assert.Contains("bclip list --group \"Work\"", Parse("group", "Work").Error, StringComparison.Ordinal);

        var title = Parse("title", "812", "Invoice", "March").Request!;
        Assert.Equal((812L, "Invoice March"), (title.Id, title.Text));
        Assert.Equal((1, "2026 budget"), (Parse("title", "-r", "1", "2026 budget").Request!.Recent, Parse("title", "-r", "1", "2026 budget").Request!.Text));
        Assert.Equal("2026", Parse("title", "2026", "-r", "1").Request!.Text);
        Assert.Equal(string.Empty, Parse("title", "812", "--remove").Request!.Text);
        Assert.NotNull(Parse("title", "812").Error);
        Assert.NotNull(Parse("title", "812", "Invoice", "--remove").Error);
        Assert.NotNull(Parse("title", "Invoice").Error);
        Assert.NotNull(Parse("title", "812", "-r", "1", "Invoice").Error);
    }

    private static CliInvocation Parse(params string[] args) => CliArguments.Parse(args, Now);
}
