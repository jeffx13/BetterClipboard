using BetterClipboard.Core.Services;

namespace BetterClipboard.Core.Settings;

/// <summary>Password managers and authenticators, by process name. Copies made in them are not recorded.</summary>
public static class KnownPasswordManagers
{
    private static IReadOnlyList<string> ProcessNames { get; } =
    [
        "1Password", "1Password-BrowserSupport", "AgileBits.OnePassword.Desktop", "Agile1pAgent",
        "authpass",
        "bdapppassmgr", "bdwtxag", "pmbxag", // Bitdefender
        "Bitwarden",
        "Buttercup",
        "CyclonisPasswordManager",
        "Dashlane", "DashlanePlugin",
        "Enpass", "EnpassHelper",
        "pwm", // ESET
        "fskey", // F-Secure
        "iCloudPasswords",
        "kpm", "kpm_tray", // Kaspersky
        "KeePass", "KeePassX", "KeePassXC",
        "keeperpasswordmanager",
        "KeeWeb",
        "Keyguard",
        "LastPass", "lastapp", "lastapp_x64", "nplastpass",
        "TrueKey",
        "mSecure",
        "Myki",
        "NordPass", "nordpass-background-app",
        "Padloc",
        "pass-winmenu",
        "passbolt",
        "PasswordBoss",
        "PasswordDepot",
        "PwdManager", // Password Manager XP
        "pwsafe",
        "Pleasant KeePass Client",
        "ProtonPass",
        "Psono",
        "qtpass",
        "RememBear.App", "RememBear",
        "RoboTaskBarIcon", "robotaskbaricon-x64", "identities", "rf-chrome-nm-host", // RoboForm
        "SafeInCloud",
        "SamsungPass",
        "SplashID Desktop",
        "PasswordManager", // Steganos
        "stpass", // Sticky Password
        "PwmTower", "PwmConsole", // Trend Micro
        "Authy Desktop",
        "Proton Authenticator", "proton-authenticator",
        "WinAuth",
        "authenticator", "yubioath-desktop", // Yubico
    ];

    /// <summary>Adds each known name to the ignored apps once: one that the user removes stays removed.</summary>
    /// <param name="ignored">The apps ignored now.</param>
    /// <param name="offered">The names that were added before.</param>
    public static (IReadOnlyList<string> Ignored, IReadOnlyList<string> Offered) Seed(IReadOnlyList<string> ignored, IReadOnlyList<string> offered)
    {
        var known = ignored.Select(CaptureRules.NormalizeProcessName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        string[] added = [.. ProcessNames.Except(offered, StringComparer.OrdinalIgnoreCase)];
        return ([.. ignored, .. added.Where(name => !known.Contains(name))], [.. offered, .. added]);
    }
}
