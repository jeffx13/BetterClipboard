using System.Diagnostics;
using System.Text;
using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Settings;

namespace BetterClipboard.Core.Tests;

public sealed class CliProtocolTests : IDisposable
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Json_RoundTripsCompactCamelCase()
    {
        var request = new CliRequest { Command = CliCommands.Grep, Query = "a\"b\nc", IgnoreCase = true, Since = new DateTimeOffset(2026, 9, 25, 8, 0, 0, TimeSpan.Zero) };
        var json = CliJson.Serialize(request);
        Assert.DoesNotContain('\n', json);
        Assert.Contains("\"command\":\"grep\"", json, StringComparison.Ordinal);
        Assert.DoesNotContain("\"text\"", json, StringComparison.Ordinal);
        Assert.Equal(request, CliJson.DeserializeRequest(json));

        var response = new CliResponse
        {
            Ok = true,
            Items = [new CliItem { Id = 7, Kind = "text", Preview = "שלום", Formats = ["CF_UNICODETEXT"], Matches = [new CliMatch(3, "line")] }],
        };
        var back = CliJson.DeserializeResponse(CliJson.Serialize(response));
        Assert.True(back.Ok);
        Assert.Equal("שלום", back.Items!.Single().Preview);
        Assert.Equal(3, back.Items!.Single().Matches!.Single().Line);
        Assert.Contains("\n", CliJson.Serialize(response, indented: true), StringComparison.Ordinal);
    }

    [Fact]
    public void Json_CarriesIdsSortBudgetAndGroups()
    {
        var request = new CliRequest { Command = CliCommands.Delete, Ids = [812, 640, 77], Sort = "size" };
        var json = CliJson.Serialize(request);
        Assert.Contains("\"ids\":[812,640,77]", json, StringComparison.Ordinal);
        Assert.Contains("\"sort\":\"size\"", json, StringComparison.Ordinal);
        var back = CliJson.DeserializeRequest(json);
        Assert.Equal([812L, 640L, 77L], back.Ids!);
        Assert.Equal("size", back.Sort);

        var response = new CliResponse
        {
            Ok = true,
            Items = [new CliItem { Id = 7, Kind = "text", Preview = "p", Groups = 2 }],
            Status = new CliStatus { Version = "0.2.12", Budget = new CliBudget { UsedBytes = 10, BudgetBytes = 100, PercentUsed = 10, CountedItems = 1, DatabaseBytes = 4096 } },
        };
        var wire = CliJson.Serialize(response);
        Assert.Contains("\"budget\":{", wire, StringComparison.Ordinal);
        var answer = CliJson.DeserializeResponse(wire);
        Assert.Equal(2, answer.Items!.Single().Groups);
        Assert.Equal((10L, (long?)100, (double?)10, 4096L), (answer.Status!.Budget!.UsedBytes, answer.Status.Budget.BudgetBytes, answer.Status.Budget.PercentUsed, answer.Status.Budget.DatabaseBytes));
        Assert.Null(CliJson.DeserializeResponse(CliJson.Serialize(new CliResponse { Ok = true, Items = [new CliItem { Id = 1, Preview = "p" }] })).Items!.Single().Groups);
    }

    [Fact]
    public void PipeName_IsPerUserAndSession()
    {
        const string sid = "S-1-5-21-1111111111-2222222222-3333333333-1001";
        var name = CliEndpoint.PipeName(sid, 1);
        Assert.Equal(name, CliEndpoint.PipeName(sid.ToLowerInvariant(), 1));
        Assert.NotEqual(name, CliEndpoint.PipeName(sid, 2));
        Assert.NotEqual(name, CliEndpoint.PipeName(sid.Replace("1001", "1002", StringComparison.Ordinal), 1));
        Assert.DoesNotContain("1111111111", name, StringComparison.Ordinal);
        Assert.StartsWith("BetterClipboard.Cli.", name, StringComparison.Ordinal);
        Assert.Equal(name + ".dir-abc", CliEndpoint.PipeName(sid, 1, "dir-abc"));
    }

    [Fact]
    public void AppPaths_InstanceScope()
    {
        var installed = new AppPaths(AppPaths.DefaultDataDirectory);
        Assert.Null(installed.InstanceScope);
        Assert.Equal(AppPaths.DefaultInstanceName, installed.InstanceName);
        Assert.Null(new AppPaths(AppPaths.DefaultDataDirectory + Path.DirectorySeparatorChar).InstanceScope);

        var isolated = new AppPaths(temp.Path);
        Assert.StartsWith("dir-", isolated.InstanceScope, StringComparison.Ordinal);
        Assert.Equal(isolated.InstanceScope, new AppPaths(temp.Path.ToUpperInvariant()).InstanceScope);
        Assert.NotEqual(isolated.InstanceScope, new AppPaths(temp.Path + "-other").InstanceScope);
        Assert.Equal($"{AppPaths.DefaultInstanceName}.{isolated.InstanceScope}", isolated.InstanceName);
    }

    [Fact]
    public void AppPaths_DataFolderBesideTheProgram()
    {
        string program = temp.Path + Path.DirectorySeparatorChar, data = Path.Combine(temp.Path, "data");
        Assert.Equal(AppPaths.DefaultDataDirectory, AppPaths.Resolve(null, program).DataDirectory);

        // The installed app, wherever its data is: bclip has to find it, and a second copy must not start beside it.
        Directory.CreateDirectory(data);
        var portable = AppPaths.Resolve(" ", program);
        Assert.Equal(data, portable.DataDirectory);
        Assert.Null(portable.InstanceScope);
        Assert.Null(AppPaths.Resolve(data.ToUpperInvariant(), program).InstanceScope);

        // A test run beside the installed app's data keeps to its own.
        var own = AppPaths.Resolve(Path.Combine(temp.Path, "own"), program);
        Assert.Equal(Path.Combine(temp.Path, "own"), own.DataDirectory);
        Assert.NotNull(own.InstanceScope);
    }

    [Fact]
    public void AppPaths_KnowsTheDataFolderByEveryName()
    {
        // As Scoop does it: apps/current leads to apps/1.0, and its data folder to persist/data.
        string version = Directory.CreateDirectory(Path.Combine(temp.Path, "apps", "1.0")).FullName;
        string kept = Directory.CreateDirectory(Path.Combine(temp.Path, "persist", "data")).FullName;
        string current = Path.Combine(temp.Path, "apps", "current");
        Link(current, version);
        Link(Path.Combine(version, "data"), kept);
        try
        {
            Assert.Equal(Path.Combine(current, "data"), AppPaths.Resolve(null, current).DataDirectory);
            foreach (string name in new[] { kept, Path.Combine(version, "data"), Path.Combine(current, "data") })
            {
                Assert.Null(AppPaths.Resolve(name, current).InstanceScope);
            }

            Assert.Equal(new AppPaths(kept).InstanceScope, new AppPaths(Path.Combine(current, "data")).InstanceScope);
        }
        finally
        {
            Directory.Delete(Path.Combine(version, "data"));
            Directory.Delete(current);
        }

        // A junction: a symbolic link needs a right that not everybody has.
        static void Link(string link, string target)
        {
            var start = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"") { CreateNoWindow = true, RedirectStandardOutput = true };
            using var mklink = Process.Start(start)!;
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }
    }

    [Fact]
    public void CfHtml_ExtractsFragment()
    {
        Assert.Equal("<b>שלום</b>", HtmlClipboardFormat.ExtractFragment(BuildCfHtml("<b>שלום</b>")));

        var noFragment = Encoding.UTF8.GetBytes("Version:0.9\r\nStartHTML:-1\r\nEndHTML:-1\r\nStartFragment:-1\r\nEndFragment:-1\r\n<p>x</p>");
        Assert.Equal("<p>x</p>", HtmlClipboardFormat.ExtractFragment(noFragment));
        Assert.Equal("<i>bare</i>", HtmlClipboardFormat.ExtractFragment(Encoding.UTF8.GetBytes("<i>bare</i>\0")));
    }

    [Fact]
    public async Task Wire_ReadsOneBoundedLine()
    {
        using var ok = new MemoryStream(Encoding.UTF8.GetBytes("{\"a\":1}\n"));
        Assert.Equal("{\"a\":1}", await CliWire.ReadLineAsync(ok, 100, TestContext.Current.CancellationToken));

        using var empty = new MemoryStream();
        Assert.Null(await CliWire.ReadLineAsync(empty, 100, TestContext.Current.CancellationToken));

        using var huge = new MemoryStream(new byte[1000]);
        await Assert.ThrowsAsync<InvalidDataException>(() => CliWire.ReadLineAsync(huge, 100, TestContext.Current.CancellationToken));

        using var cut = new MemoryStream(Encoding.UTF8.GetBytes("{\"a\":"));
        await Assert.ThrowsAsync<IOException>(() => CliWire.ReadLineAsync(cut, 100, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Settings_TryReadSnapshot_HasNoSideEffects()
    {
        var path = Path.Combine(temp.Path, "settings.json");
        Assert.False(SettingsStore.TryReadSnapshot(path)!.EnableCommandLine);

        File.WriteAllText(path, "{ \"EnableCommandLine\": true }");
        Assert.True(SettingsStore.TryReadSnapshot(path)!.EnableCommandLine);

        File.WriteAllText(path, "{ corrupt");
        Assert.Null(SettingsStore.TryReadSnapshot(path));
        Assert.Equal("{ corrupt", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(temp.Path));
    }

    private static byte[] BuildCfHtml(string fragment)
    {
        const string headerTemplate = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        const string prefix = "<html><body><!--StartFragment-->";
        const string suffix = "<!--EndFragment--></body></html>";
        int headerLength = string.Format(System.Globalization.CultureInfo.InvariantCulture, headerTemplate, 0, 0, 0, 0).Length;
        int startHtml = headerLength;
        int startFragment = startHtml + Encoding.UTF8.GetByteCount(prefix);
        int endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        int endHtml = endFragment + Encoding.UTF8.GetByteCount(suffix);
        var header = string.Format(System.Globalization.CultureInfo.InvariantCulture, headerTemplate, startHtml, endHtml, startFragment, endFragment);
        return Encoding.UTF8.GetBytes(header + prefix + fragment + suffix);
    }
}
