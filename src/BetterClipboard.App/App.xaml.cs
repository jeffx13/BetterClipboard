using BetterClipboard.Core;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Windows.Input;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace BetterClipboard.App;

public partial class App : Application
{
    private readonly StartupOptions options;
    private readonly SingleInstance instance;
    private readonly AppPaths paths;

    public App(StartupOptions options, SingleInstance instance, AppPaths paths)
    {
        this.options = options;
        this.instance = instance;
        this.paths = paths;
        InitializeComponent();

        // The app lives in the notification area; closing its last window must not end it.
        DispatcherShutdownMode = DispatcherShutdownMode.OnExplicitShutdown;
        UnhandledException += (_, e) =>
        {
            AppLog.Error("Unhandled UI exception.", e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) => AppLog.Error("Unhandled exception (process terminating).", e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLog.Error("Unobserved task exception.", e.Exception);
            e.SetObserved();
        };
    }

    internal static bool StartupFailed { get; private set; }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        var ui = DispatcherQueue.GetForCurrentThread();
        var controller = new AppController(ui, options, paths);
        try
        {
#if DEBUG
            if (BetterClipboard.Windows.Diagnostics.Headless.IsOn)
            {
                Dev.Harness.Attach();
                controller.Start();
                Dev.Harness.Run(controller);
                return;
            }
#endif
            controller.Start();
        }
        catch (Exception ex)
        {
            AppLog.Error("Startup failed.", ex);
            AppLog.Shutdown();
            StartupFailed = true;
            Exit();
            return;
        }

        instance.Listen(command => ui.TryEnqueueGuarded(() =>
        {
            switch (command)
            {
                case InstanceCommand.ShowFlyout:
                    controller.ShowFlyout(ForegroundContext.Capture());
                    break;
                case InstanceCommand.Exit:
                    _ = controller.ExitAsync();
                    break;
                default:
                    controller.ShowSettings();
                    break;
            }
        }));
    }
}
