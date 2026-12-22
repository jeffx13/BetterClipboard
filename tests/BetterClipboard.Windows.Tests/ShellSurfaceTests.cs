using BetterClipboard.Windows.Input;
using BetterClipboard.Windows.Interop;

namespace BetterClipboard.Windows.Tests;

public sealed class ShellSurfaceTests
{
    /// <summary>Start, Search, Quick settings and Task View have a z-order band each; Esc goes to no other window.</summary>
    [Fact]
    public void Bands_TellWhatEscCloses()
    {
        uint[] bands = [.. Enumerable.Range(0, 20).Select(band => (uint)band)];
        Assert.Equal([4u, 5u, 6u, 13u], bands.Where(ShellSurfaces.IsClosable));
        Assert.Equal([0u, 1u, 2u, 12u], bands.Where(band => !ShellSurfaces.IsShellBand(band)));
    }

    [Fact]
    public void AnAppsWindow_IsNoShellWindow()
    {
        using var window = new MessageWindowThread("Shell surface test", messageOnly: false);
        foreach (nint handle in new[] { 0, window.Handle })
        {
            Assert.False(ShellSurfaces.IsShellWindow(handle));
            Assert.False(ShellSurfaces.ClosesOnEsc(handle));
            Assert.Null(ShellSurfaces.SearchBounds(handle));
        }
    }
}
