using BetterClipboard.Windows.Shell;
using Microsoft.Win32;

namespace BetterClipboard.Windows.Tests;

public sealed class StartupRegistrationTests : IDisposable
{
    private const string Exe = @"C:\Apps\Better Clipboard\BetterClipboard.exe";
    private const string Run = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

    private readonly string path = $@"Software\BetterClipboard-Tests\{Guid.NewGuid():N}";
    private readonly RegistryKey user;

    public StartupRegistrationTests() => user = Registry.CurrentUser.CreateSubKey(path, writable: true);

    public void Dispose()
    {
        user.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(path, throwOnMissingSubKey: false);
    }

    [Fact]
    public void SwitchingOnAndOff_ChangesOnlyTheAppsOwnEntry()
    {
        using var run = user.CreateSubKey(Run);
        run.SetValue("Other", "other.exe");
        Assert.False(StartupRegistration.IsEnabled(Exe, user));

        StartupRegistration.SetEnabled(true, Exe, user);
        Assert.True(StartupRegistration.IsEnabled(Exe, user));
        Assert.Equal($"\"{Exe}\" --background", run.GetValue("BetterClipboard"));

        StartupRegistration.SetEnabled(false, Exe, user);
        Assert.False(StartupRegistration.IsEnabled(Exe, user));
        Assert.Equal(["Other"], run.GetValueNames());
    }

    [Theory]
    [InlineData(new byte[] { 2, 0, 0, 0 }, true)]
    [InlineData(new byte[] { 3, 0, 0, 0 }, false)]
    [InlineData(new byte[0], true)]
    public void SwitchedOffInWindows_CountsAsOff(byte[] mark, bool enabled)
    {
        StartupRegistration.SetEnabled(true, Exe, user);
        using var approved = user.CreateSubKey(Approved);
        approved.SetValue("BetterClipboard", mark);
        Assert.Equal(enabled, StartupRegistration.IsEnabled(Exe, user));

        StartupRegistration.SetEnabled(true, Exe, user);
        Assert.True(StartupRegistration.IsEnabled(Exe, user));
    }
}
