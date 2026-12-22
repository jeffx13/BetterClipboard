using System.Globalization;
using BetterClipboard.Core;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Localization;
using BetterClipboard.Core.Settings;
using BetterClipboard.Windows.Diagnostics;
using BetterClipboard.Windows.Shell;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace BetterClipboard.App;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == ConsoleCommandHistory.HelperSwitch)
        {
            using var output = Console.OpenStandardOutput();
            return ConsoleCommandHistory.RunHelper(args, output);
        }

        var paths = AppPaths.ResolveDefault();
        if (CrashWatch.IsWatcher(args))
        {
            AppLog.Initialize(paths.LogDirectory);
            return CrashWatch.RunWatcher(args, () => AskToStartAgain(paths));
        }

        var options = StartupOptions.Parse(args);
        using var instance = new SingleInstance(paths.InstanceName);
        if (!instance.IsPrimary)
        {
            if (!options.Background)
            {
                instance.Signal(options.Command);
            }

            return 0;
        }

        if (options.Command == InstanceCommand.Exit)
        {
            return 0;
        }

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(start =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(options, instance, paths);
        });
        return App.StartupFailed ? CrashWatch.StartFailed : 0;
    }

    private static bool AskToStartAgain(AppPaths paths)
    {
        UiText.Language = SettingsStore.TryReadSnapshot(paths.SettingsPath)?.InterfaceLanguage ?? CultureInfo.CurrentUICulture.Name;
        return MessageBox.Ask(
            UiText.Format($"BetterClipboard crashed several times in a row, so it was not started again. The logs in {paths.LogDirectory} say why.\n\nStart it once more?"),
            AppPaths.DefaultInstanceName);
    }
}
