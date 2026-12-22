using BetterClipboard.Windows.Clipboard;
using BetterClipboard.Windows.Interop;

namespace BetterClipboard.Windows.Tests;

/// <summary>Copies a script makes while the panel is open must not be attributed to BetterClipboard.</summary>
public sealed class SourceAppResolverTests
{
    [Fact]
    public void ForegroundGuess_NeverNamesThisProcess()
    {
        var resolver = new SourceAppResolver();
        using var ownWindow = new MessageWindowThread("SourceTest", messageOnly: false);

        var asOwner = resolver.ProcessOf(ownWindow.Handle);
        Assert.Equal(Path.GetFileNameWithoutExtension(Environment.ProcessPath), asOwner?.Name, ignoreCase: true);

        Assert.Null(resolver.ForegroundGuess(ownWindow.Handle));
        Assert.Null(resolver.ForegroundGuess(0));
        Assert.Null(resolver.ProcessOf(0));
    }
}
