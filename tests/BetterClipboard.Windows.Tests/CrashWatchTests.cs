using System.Diagnostics;
using BetterClipboard.Windows.Diagnostics;

namespace BetterClipboard.Windows.Tests;

public sealed class CrashWatchTests
{
    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(-1, false)] // ended by Task Manager
    [InlineData(unchecked((int)0xC000013A), false)] // Ctrl+C
    [InlineData(unchecked((int)0xC0000005), true)]
    [InlineData(unchecked((int)0xE0434352), true)]
    [InlineData(CrashWatch.StartFailed, true)]
    public void ExitCode_TellsACrashFromAnEnd(int code, bool isCrash)
    {
        Assert.Equal(isCrash, CrashWatch.IsCrash(code));
        using var app = Start($"/c exit {code}");
        using var beat = new AutoResetEvent(false);
        Assert.Equal(isCrash, CrashWatch.WaitForCrash(app, beat, TimeSpan.FromSeconds(30)) is not null);
    }

    [Fact]
    public async Task AnAppThatStopsBeating_IsEnded()
    {
        using var app = Start("/c pause");
        using var beat = new AutoResetEvent(false);
        int beats = 0;
        var watching = Task.Run(() => CrashWatch.WaitForCrash(app, beat, TimeSpan.FromMilliseconds(5), () => beats++));

        // A slow start is no freeze: only a missed beat after the first one counts.
        await Task.Delay(150, TestContext.Current.CancellationToken);
        Assert.False(watching.IsCompleted);
        beat.Set();

        Assert.NotNull(await watching.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.True(app.HasExited);
        Assert.Equal(1, beats);
    }

    [Theory]
    [InlineData(null, new long[] { 1000 })]
    [InlineData("400,401,999", new long[] { 401, 999, 1000 })]
    [InlineData("x,-5,,999", new long[] { 999, 1000 })]
    public void Crashes_CountFor10Minutes(string? earlier, long[] expected) => Assert.Equal(expected, CrashWatch.WithCrashAt(1000, earlier));

    private static Process Start(string arguments) => Process.Start(new ProcessStartInfo("cmd.exe", arguments)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
    })!;
}
