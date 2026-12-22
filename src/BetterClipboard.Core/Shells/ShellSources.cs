using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Shells;

/// <summary>
/// The names say which tab an item belongs to. A copy made in a terminal carries the terminal's name, so only commands kept from a
/// tab have these.
/// </summary>
public static class ShellSources
{
    public const string PowerShellName = "PowerShell";

    public const string CmdName = "Command Prompt";

    public static SourceAppInfo For(ShellKind shell) => shell == ShellKind.PowerShell
        ? new SourceAppInfo("powershell", null, PowerShellName)
        : new SourceAppInfo("cmd", null, CmdName);

    public static ClipOrigin OriginOf(ShellKind shell) => shell == ShellKind.PowerShell ? ClipOrigin.PowerShell : ClipOrigin.Cmd;
}
