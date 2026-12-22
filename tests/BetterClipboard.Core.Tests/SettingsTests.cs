using System.Text.Json;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;

namespace BetterClipboard.Core.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly TempDirectory temp = TestData.NewTempDirectory();

    private string FilePath => Path.Combine(temp.Path, "settings.json");

    public void Dispose() => temp.Dispose();

    [Fact]
    public void NoFile_MeansTheUsualSettings()
    {
        var settings = new SettingsStore(FilePath).Load();

        Assert.Equal(["Win+V"], settings.OpenHotkeys);
        Assert.Equal((0, 16_384), (settings.RetentionDays, settings.MaxTotalSizeMB));
        Assert.True(settings.LeaveFocusInApp);
        Assert.False(File.Exists(FilePath));
    }

    [Fact]
    public void Changes_AreToldAndSurviveARestart()
    {
        var store = new SettingsStore(FilePath);
        store.Load();
        AppSettings? told = null;
        store.Changed += (_, settings) => told = settings;

        store.Update(settings => settings.WithOpenHotkeys(["Alt+Win+V", "Ctrl+Alt+F9"]) with
        {
            Placement = FlyoutPlacement.CenterScreen,
            CenterOnMainScreen = true,
            Theme = AppTheme.Dark,
            InterfaceLanguage = "ru",
            LinesPerCard = 7,
            CodeFont = "Consolas",
            LeaveFocusInApp = false,
            PasteOnSelect = false,
            RetentionDays = 30,
            FlyoutWidth = 612,
            LastTab = "Links",
            TabOrder = ["Links", "Pinned"],
            HiddenTabs = ["Files"],
            TextViewerTextSize = 1.2,
        });

        Assert.Same(store.Current, told);
        Assert.Equal(["Alt+Win+V", "Ctrl+Alt+F9"], told!.OpenHotkeys);
        Assert.Equal(JsonSerializer.Serialize(told), JsonSerializer.Serialize(new SettingsStore(FilePath).Load()));
        Assert.Contains("\"CenterScreen\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void Values_StayWithinTheirBounds()
    {
        var settings = Read("""
            {
              "SchemaVersion": 2, "MaxItems": 50, "ShowSomethingGone": true,
              "OpenHotkey": " Win+V ", "ExtraOpenHotkeys": ["", "win + v", "Alt+Win+V", "ALT+WIN+V", null],
              "LinesPerCard": 0, "FlyoutWidth": 100, "FlyoutHeight": 999999, "RetentionDays": -1, "MaxTotalSizeMB": 2048,
              "Placement": 42, "CenterOnMainScreen": true, "LastTab": "Nowhere", "TabOrder": ["Run", "run", "Nowhere", "All"], "HiddenTabs": null,
              "TextViewerTextSize": 99
            }
            """);

        Assert.Equal(["Win+V", "Alt+Win+V"], settings.OpenHotkeys);
        Assert.Equal((1, AppSettings.MinFlyoutWidth, AppSettings.MaxFlyoutSize), (settings.LinesPerCard, settings.FlyoutWidth, settings.FlyoutHeight));
        Assert.Equal((0, 2048), (settings.RetentionDays, settings.MaxTotalSizeMB));
        Assert.Equal((FlyoutPlacement.NearCaret, true), (settings.Placement, settings.CenterOnMainScreen));
        Assert.Equal("All", settings.LastTab);
        Assert.Equal(["Run"], settings.TabOrder);
        Assert.Empty(settings.HiddenTabs);
        Assert.Equal(AppSettings.MaxTextScale, settings.TextViewerTextSize);
    }

    [Fact]
    public void DamagedFile_IsSetAside()
    {
        Assert.Equal("Win+V", Read("{ not json").OpenHotkey);
        Assert.False(File.Exists(FilePath));
        Assert.Equal("{ not json", File.ReadAllText(Assert.Single(Directory.GetFiles(temp.Path, "settings.json.corrupt-*"))));
    }

    /// <summary>Another program may hold the file for a moment, such as a backup: the settings in it must not be lost.</summary>
    [Fact]
    public void UnreadableFile_IsNotOverwritten()
    {
        File.WriteAllText(FilePath, """{ "LinesPerCard": 9 }""");
        var store = new SettingsStore(FilePath);
        using (new FileStream(FilePath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            store.Load();
        }

        store.Update(settings => settings with { PasteOnSelect = false });

        Assert.False(store.Current.PasteOnSelect);
        Assert.NotNull(store.SaveProblem);
        Assert.Equal(9, new SettingsStore(FilePath).Load().LinesPerCard);
    }

    [Fact]
    public void PasswordManagers_AreIgnoredUntilTheUserRemovesOne()
    {
        var first = Read("""{ "IgnoredApps": ["Vault", "keepass.EXE"] }""");
        Assert.Equal(["Vault", "keepass.EXE"], first.IgnoredApps.Take(2));
        Assert.Contains("Bitwarden", first.IgnoredApps);
        Assert.DoesNotContain("KeePass", first.IgnoredApps);
        Assert.Equal(first.IgnoredApps, first.Normalize().IgnoredApps);

        var store = new SettingsStore(FilePath);
        store.Load();
        store.Update(settings => settings with { IgnoredApps = [.. settings.IgnoredApps.Where(app => app != "Bitwarden")] });
        var restarted = new SettingsStore(FilePath).Load();
        Assert.DoesNotContain("Bitwarden", restarted.IgnoredApps);
        Assert.Contains("KeePassXC", restarted.IgnoredApps);

        // A name that a later version adds arrives once.
        var updated = (restarted with { IgnoredApps = ["Vault"], SeededIgnoredApps = [.. restarted.SeededIgnoredApps.Where(app => app != "WinAuth")] }).Normalize();
        Assert.Equal(["Vault", "WinAuth"], updated.IgnoredApps);
    }

    [Fact]
    public void Rules_FollowTheSettings()
    {
        var rules = CaptureRules.FromSettings(new AppSettings { MaxTotalSizeMB = 1, RetentionDays = 2, IgnoredApps = [@"C:\Apps\Vault.EXE", " Safe "] });

        Assert.Equal((TimeSpan.FromDays(2), 1L << 20), (rules.Retention.MaxAge, rules.Retention.MaxTotalBytes));
        Assert.True(rules.IsIgnored(new SourceAppInfo("vault", null, "Vault")));
        Assert.True(rules.IsIgnored(new SourceAppInfo("Safe", null, "Safe")));
        Assert.False(rules.IsIgnored(new SourceAppInfo("notepad", null, "Notepad")));
        Assert.False(rules.IsIgnored(null));
        Assert.Null(CaptureRules.FromSettings(new AppSettings()).Retention.MaxAge);
    }

    private AppSettings Read(string json)
    {
        File.WriteAllText(FilePath, json);
        return new SettingsStore(FilePath).Load();
    }
}
