using System.Diagnostics;
using BetterClipboard.Core.Diagnostics;
using Microsoft.Win32;

namespace BetterClipboard.Windows.Shell;

/// <summary>The switch of Windows' own clipboard history (Win+V).</summary>
public static class WindowsClipboardSettings
{
    private const string ClipboardKeyPath = @"Software\Microsoft\Clipboard";
    private const string PolicyKeyPath = @"SOFTWARE\Policies\Microsoft\Windows\System";

    /// <returns>Null when never set, which means off.</returns>
    public static bool? IsWindowsHistoryEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(ClipboardKeyPath);
        return key?.GetValue("EnableClipboardHistory") is int value ? value != 0 : null;
    }

    public static bool IsWindowsHistoryBlockedByPolicy()
    {
        using var machine = Registry.LocalMachine.OpenSubKey(PolicyKeyPath);
        using var user = Registry.CurrentUser.OpenSubKey(PolicyKeyPath);
        return machine?.GetValue("AllowClipboardHistory") is 0 || user?.GetValue("AllowClipboardHistory") is 0;
    }

    public static void SetWindowsHistoryEnabled(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(ClipboardKeyPath, writable: true);
        key.SetValue("EnableClipboardHistory", enabled ? 1 : 0, RegistryValueKind.DWord);
    }
}
