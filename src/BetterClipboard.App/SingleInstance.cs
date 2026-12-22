namespace BetterClipboard.App;

/// <summary>What a second start tells the running copy.</summary>
public enum InstanceCommand
{
    Activate,
    ShowFlyout,
    Exit,
}

/// <summary>One running copy per user session and data folder; later starts hand it their command and end.</summary>
public sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle[] commands;
    private readonly ManualResetEvent stop = new(false);
    private Thread? listener;

    public SingleInstance(string name)
    {
        mutex = new Mutex(initiallyOwned: true, $@"Local\{name}.Instance", out bool first);
        IsPrimary = first;
        commands = Enum.GetValues<InstanceCommand>()
            .Select(command => new EventWaitHandle(false, EventResetMode.AutoReset, $@"Local\{name}.{command}"))
            .ToArray();
    }

    public bool IsPrimary { get; }

    public static bool IsRunning(string name)
    {
        if (!Mutex.TryOpenExisting($@"Local\{name}.Instance", out var running))
        {
            return false;
        }

        running.Dispose();
        return true;
    }

    public void Signal(InstanceCommand command) => commands[(int)command].Set();

    /// <summary>Calls <paramref name="onCommand"/> on a thread of its own for every later start's command.</summary>
    public void Listen(Action<InstanceCommand> onCommand)
    {
        WaitHandle[] handles = [stop, .. commands];
        listener = new Thread(() =>
        {
            int signaled;
            while ((signaled = WaitHandle.WaitAny(handles)) > 0)
            {
                onCommand((InstanceCommand)(signaled - 1));
            }
        })
        {
            IsBackground = true,
            Name = "BetterClipboard.Commands",
        };
        listener.Start();
    }

    public void Dispose()
    {
        stop.Set();
        listener?.Join(TimeSpan.FromSeconds(1));
        mutex.Dispose();
        foreach (var command in commands)
        {
            command.Dispose();
        }

        stop.Dispose();
    }
}
