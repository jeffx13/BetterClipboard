using System.Security.Principal;
using Microsoft.Win32;

namespace BetterClipboard.Windows.Security;

/// <summary>What the history is bound to. Not secret, but it identifies the PC and the user, so it must not end up in a log.</summary>
public sealed record MachineIdentity(string MachineGuid, string UserSid)
{
    public static MachineIdentity Current()
    {
        // The 64-bit view: a 32-bit process would look into Wow6432Node, which has no MachineGuid.
        using var localMachine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var cryptography = localMachine.OpenSubKey(@"SOFTWARE\Microsoft\Cryptography");
        var machineGuid = cryptography?.GetValue("MachineGuid") as string;
        if (string.IsNullOrWhiteSpace(machineGuid))
        {
            throw new InvalidOperationException(@"HKLM\SOFTWARE\Microsoft\Cryptography\MachineGuid is missing; cannot bind the history to this machine.");
        }

        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new InvalidOperationException("The process token has no user SID.");
        return new MachineIdentity(machineGuid, sid);
    }

    public override string ToString() => "MachineIdentity { redacted }";
}
