using BetterClipboard.Core.Integrations;
using BetterClipboard.Windows.Clipboard;
using BetterClipboard.Windows.Integrations;

namespace BetterClipboard.Windows.Tests;

public sealed class WindowsScreenshotsLocatorTests
{
    [Theory]
    [InlineData("SnippingTool.exe", "Snipping Tool", "SnippingTool.exe", "Snipping Tool")]
    [InlineData("snippingtool.EXE", "Snipping Tool", "SnippingTool.exe", "Snipping Tool")]
    [InlineData("Notepad", "Microsoft® Windows® Operating System", "notepad.exe", "Notepad")]
    [InlineData("Electron", "Slack", "slack.exe", "Slack")]
    [InlineData(" ", "Paint", "mspaint.exe", "Paint")]
    [InlineData("x.exe", null, "x.exe", null)]
    [InlineData(null, null, "x.exe", null)]
    public void ChooseDisplayName_SkipsTheFileName(string? description, string? product, string fileName, string? expected) =>
        Assert.Equal(expected, SourceAppResolver.ChooseDisplayName(description, product, fileName));

    [Fact]
    public void ResolveFolder_OverrideOrKnownFolder()
    {
        var previous = Environment.GetEnvironmentVariable(WindowsScreenshotsLocator.FolderOverrideVariable);
        try
        {
            var fake = Path.Combine(Path.GetTempPath(), "BetterClipboard.Tests", "BC-TEST Screenshots");
            Environment.SetEnvironmentVariable(WindowsScreenshotsLocator.FolderOverrideVariable, fake);
            Assert.Equal(fake, WindowsScreenshotsLocator.ResolveFolder());

            Environment.SetEnvironmentVariable(WindowsScreenshotsLocator.FolderOverrideVariable, null);
            var real = WindowsScreenshotsLocator.ResolveFolder();
            Assert.False(string.IsNullOrEmpty(real));
            Assert.True(Path.IsPathFullyQualified(real));
        }
        finally
        {
            Environment.SetEnvironmentVariable(WindowsScreenshotsLocator.FolderOverrideVariable, previous);
        }
    }

    [Fact]
    public void FindSnippingTool_AndItsSettings_NeverThrow()
    {
        var path = WindowsScreenshotsLocator.FindSnippingTool();
        if (path is not null)
        {
            Assert.True(File.Exists(path));
            Assert.Equal(WindowsScreenshots.SnippingToolExecutableName, Path.GetFileName(path), ignoreCase: true);
        }

        _ = WindowsScreenshotsLocator.SnippingToolSavesFiles();
    }
}
