using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace BetterClipboard.App.Panel;

/// <summary>Windows' acrylic, drawn for a window that is never the active one too. WinUI's own turns solid there.</summary>
public sealed partial class SteadyAcrylic : SystemBackdrop
{
    private DesktopAcrylicController? controller;

    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop connectedTarget, XamlRoot xamlRoot)
    {
        base.OnTargetConnected(connectedTarget, xamlRoot);
        Renew(connectedTarget, xamlRoot);
    }

    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop disconnectedTarget)
    {
        base.OnTargetDisconnected(disconnectedTarget);
        controller?.Dispose();
        controller = null;
    }

    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot)
    {
        base.OnDefaultSystemBackdropConfigurationChanged(target, xamlRoot);
        if (controller is not null)
        {
            Renew(target, xamlRoot);
        }
    }

    /// <summary>A controller keeps the colors of the theme it started with, so a new theme gets a new one.</summary>
    private void Renew(ICompositionSupportsSystemBackdrop target, XamlRoot xamlRoot) => UiCallbacks.Run(() =>
    {
        controller?.Dispose();
        controller = null;
        if (DesktopAcrylicController.IsSupported())
        {
            var wanted = GetDefaultSystemBackdropConfiguration(target, xamlRoot);
            controller = new DesktopAcrylicController();
            controller.SetSystemBackdropConfiguration(new SystemBackdropConfiguration { IsInputActive = true, Theme = wanted.Theme, IsHighContrast = wanted.IsHighContrast });
            controller.AddSystemBackdropTarget(target);
        }
    });
}
