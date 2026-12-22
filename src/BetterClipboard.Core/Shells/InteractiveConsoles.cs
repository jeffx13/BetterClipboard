namespace BetterClipboard.Core.Shells;

/// <summary>
/// Which cmd.exe processes are windows somebody types in. Tools start cmd all the time, and every look at one costs a helper
/// process. One whose parent has ended counts as a window: a wrong guess costs one look at an empty list.
/// </summary>
public static class InteractiveConsoles
{
    private static readonly IReadOnlySet<string> Hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe",           // Start menu, Win+R, a shortcut, the address bar
        "WindowsTerminal.exe",    // Windows Terminal (and its Preview) starts each tab's shell itself
        "OpenConsole.exe",
        "Code.exe",               // VS Code's integrated terminal
        "Code - Insiders.exe",
        "Cursor.exe",
        "devenv.exe",             // Visual Studio's terminal
        "rider64.exe",
        "idea64.exe",
        "pycharm64.exe",
        "webstorm64.exe",
        "clion64.exe",
        "goland64.exe",
        "ConEmu64.exe",
        "ConEmu.exe",
        "ConEmuC64.exe",
        "ConEmuC.exe",
        "Tabby.exe",
        "wezterm-gui.exe",
        "alacritty.exe",
        "Hyper.exe",
        "mintty.exe",
        "Far.exe",
        "TOTALCMD64.EXE",
        "TOTALCMD.EXE",
        "doublecmd.exe",
        "Taskmgr.exe",            // Task Manager › Run new task
        "BetterClipboard.exe",    // the Run tab's Ctrl+Enter
        "powershell_ise.exe",
    };

    private static readonly IReadOnlySet<string> PassThrough = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe",
        "powershell.exe",
        "pwsh.exe",
        "conhost.exe",
    };

    public const int MaxDepth = 16;

    public static bool IsInteractive(uint processId, IReadOnlyDictionary<uint, (string Name, uint Parent)> processes)
    {
        if (!processes.TryGetValue(processId, out var current))
        {
            return false;
        }

        var visited = new HashSet<uint> { processId };
        for (int depth = 0; depth < MaxDepth; depth++)
        {
            // A parent id equal to an id already walked (or 0, the idle process) is a reused id, not a parent.
            if (current.Parent == 0 || !visited.Add(current.Parent) || !processes.TryGetValue(current.Parent, out var parent))
            {
                return true; // the parent has exited (see remarks)
            }

            if (Hosts.Contains(parent.Name))
            {
                return true;
            }

            if (!PassThrough.Contains(parent.Name))
            {
                return false;
            }

            current = parent;
        }

        return false;
    }
}
