using BetterClipboard.Windows.Integrations;

namespace BetterClipboard.Windows.Tests;

public sealed class ShareXFolderRuleTests
{
    [Theory]
    [InlineData("%y-%mo", "2026-09", true)]
    [InlineData("%y-%mo", "Camera-Roll", false)]
    [InlineData("%y-%mo", "2026-09\\nested", false)]
    [InlineData("%y-%mo", "", false)]
    [InlineData("", "", true)]
    [InlineData("", "2026-09", false)]
    [InlineData("%pn\\%y", "Code\\2026", true)]
    [InlineData("%pn\\%y", "Code\\26", false)]
    [InlineData("Shots-%ra{10}", "Shots-AbC123xYz9", true)]
    [InlineData("Shots-%ra{10}", "Other-AbC123xYz9", false)]
    [InlineData("%mon2 %yy", "September 26", true)]
    [InlineData("%y\\%mo\\%d", "2026\\09\\25", true)]
    [InlineData("%Y", "%Y", true)]
    [InlineData("%Y", "2026", false)]
    [InlineData("100%", "100%", true)]
    [InlineData("%t", "", true)]
    public void Contains_FollowsTheShareXPattern(string pattern, string folder, bool expected)
    {
        var rule = new ShareXFolderRule(@"C:\Shots", pattern);
        var file = folder.Length == 0 ? @"C:\Shots\a.png" : $@"C:\Shots\{folder}\a.png";
        Assert.Equal(expected, rule.Contains(file));
    }

    [Fact]
    public void Contains_ComparesTheRootLikeWindows()
    {
        var rule = new ShareXFolderRule(@"C:\Shots\", "%y-%mo");
        Assert.Equal(@"C:\Shots", rule.Root);
        Assert.True(rule.Contains(@"c:\SHOTS\2026-09\A.PNG"));
        Assert.False(rule.Contains(@"C:\ShotsX\2026-09\a.png"));
        Assert.False(rule.Contains(@"relative\2026-09\a.png"));
        Assert.Throws<ArgumentException>(() => new ShareXFolderRule(@"relative\root", "%y"));
    }

    [Fact]
    public void ToRegex_DefaultPattern() => Assert.Equal(@"^\d{4}-\d{2}$", ShareXFolderRule.ToRegex("%y-%mo"));

    [Fact]
    public void Equality_IgnoresRootCaseOnly()
    {
        Assert.Equal(new ShareXFolderRule(@"C:\Shots", "%y"), new ShareXFolderRule(@"c:\shots\", "%y"));
        Assert.NotEqual(new ShareXFolderRule(@"C:\Shots", "%y"), new ShareXFolderRule(@"C:\Shots", "%Y"));
        Assert.Single(new[] { new ShareXFolderRule(@"C:\A", ""), new ShareXFolderRule(@"C:\a", "") }.Distinct());
    }

    [Fact]
    public void MinimalRoots_DropsDuplicatesAndNestedFolders()
    {
        var roots = ShareXFolderRule.MinimalRoots(
        [
            new ShareXFolderRule(@"C:\A", "%y"),
            new ShareXFolderRule(@"C:\A\B", ""),
            new ShareXFolderRule(@"C:\AB", ""),
            new ShareXFolderRule(@"c:\a", "%pn"),
        ]);
        Assert.Equal([@"C:\A", @"C:\AB"], roots);
    }

    [Theory]
    [InlineData(@"D:\Shots\%y-%mo", @"D:\Shots", "%y-%mo")]
    [InlineData(@"D:\Shots\Game-%pn\%y", @"D:\Shots", @"Game-%pn\%y")]
    [InlineData(@"D:\100%\Shots\%y", @"D:\100%\Shots", "%y")]
    [InlineData(@"D:\Shots", @"D:\Shots", "")]
    [InlineData(@"D:\Shots\", @"D:\Shots", "")]
    [InlineData(@"D:\%y", @"D:\", "%y")]
    [InlineData(@"\\server\share\Shots\%y", @"\\server\share\Shots", "%y")]
    [InlineData(@"%y\Shots", null, null)]
    [InlineData(@"relative\%y", null, null)]
    [InlineData("  ", null, null)]
    public void SplitPattern_FindsTheFixedRoot(string pattern, string? root, string? relative)
    {
        var parts = ShareXLocator.SplitPattern(pattern);
        Assert.Equal(root, parts?.Root);
        Assert.Equal(relative, parts?.Relative);
    }

    /// <summary>LocalApplicationData exists for every profile; GetFolderPath answers "" for a folder that is missing.</summary>
    [Fact]
    public void ExpandFolderVariables_LikeShareX()
    {
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.Equal(Path.Combine(local, "%y"), ShareXLocator.ExpandFolderVariables(@"%localapplicationdata%\%y"));
        Assert.Equal(Environment.GetEnvironmentVariable("USERPROFILE") + @"\Shots", ShareXLocator.ExpandFolderVariables(@"%USERPROFILE%\Shots"));
        Assert.Equal("", ShareXLocator.ExpandFolderVariables(""));
    }
}

public sealed class ShareXLocatorTests : IDisposable
{
    private readonly TempDirectory temp = new();
    private readonly string documents;
    private readonly string localAppData;
    private readonly string install;

    public ShareXLocatorTests()
    {
        documents = temp.Folder("Documents");
        localAppData = temp.Folder("LocalAppData");
        install = Path.Combine(temp.Path, "Program Files", "ShareX");
    }

    public void Dispose() => temp.Dispose();

    [Fact]
    public void Resolve_NothingThere_IsNotFound()
    {
        var found = ShareXLocator.Resolve(Inputs());
        Assert.False(found.IsInstalled);
        Assert.Empty(found.Folders);
        Assert.Empty(found.WatchFolders);
    }

    [Fact]
    public void Resolve_PersonalFolderOnly_UsesDefaults()
    {
        var personal = Directory.CreateDirectory(Path.Combine(documents, "ShareX")).FullName;
        var found = ShareXLocator.Resolve(Inputs());
        Assert.True(found.IsInstalled);
        Assert.Null(found.ExecutablePath);
        Assert.Equal(personal, found.PersonalFolder);
        Assert.Equal([new ShareXFolderRule(Path.Combine(personal, "Screenshots"), "%y-%mo")], found.Folders);
        Assert.Equal("-thumbnail", found.ThumbnailSuffix);
    }

    [Fact]
    public void Resolve_InstalledNeverStarted()
    {
        CreateInstall();
        var found = ShareXLocator.Resolve(Inputs(install));
        Assert.True(found.IsInstalled);
        Assert.Equal(Path.Combine(install, "ShareX.exe"), found.ExecutablePath);
        Assert.Equal(Path.Combine(documents, "ShareX", "Screenshots"), found.Folders.Single().Root);
    }

    [Fact]
    public void Resolve_PersonalFolderPrecedence()
    {
        CreateInstall();
        var configured = temp.Folder("FromCfg");
        Directory.CreateDirectory(Path.Combine(documents, "ShareX"));
        File.WriteAllText(Path.Combine(documents, "ShareX", "PersonalPath.cfg"), configured + Environment.NewLine);
        Assert.Equal(configured, ShareXLocator.Resolve(Inputs(install)).PersonalFolder);

        var registry = temp.Folder("FromRegistry");
        Assert.Equal(registry, ShareXLocator.Resolve(Inputs(install, registry)).PersonalFolder);

        File.WriteAllText(Path.Combine(install, "Portable"), string.Empty);
        Assert.Equal(Path.Combine(install, "ShareX"), ShareXLocator.Resolve(Inputs(install, registry)).PersonalFolder);
    }

    [Fact]
    public void Resolve_CfgNextToExe_RelativeToProgramFolder()
    {
        CreateInstall();
        File.WriteAllText(Path.Combine(install, "PersonalPath.cfg"), "Data");
        Directory.CreateDirectory(Path.Combine(documents, "ShareX"));
        File.WriteAllText(Path.Combine(documents, "ShareX", "PersonalPath.cfg"), Path.Combine(temp.Path, "Loser"));
        Assert.Equal(Path.Combine(install, "Data"), ShareXLocator.Resolve(Inputs(install)).PersonalFolder);
    }

    [Fact]
    public void Resolve_LegacyCfgInLocalAppData()
    {
        var legacy = temp.Folder("Legacy");
        Directory.CreateDirectory(Path.Combine(localAppData, "ShareX"));
        File.WriteAllText(Path.Combine(localAppData, "ShareX", "PersonalPath.cfg"), legacy);
        CreateInstall();
        Assert.Equal(legacy, ShareXLocator.Resolve(Inputs(install)).PersonalFolder);
    }

    [Fact]
    public void Resolve_ReadsApplicationConfig()
    {
        var personal = Directory.CreateDirectory(Path.Combine(documents, "ShareX")).FullName;
        var fallback = temp.Folder("Fallback");
        var overrideRoot = Path.Combine(temp.Path, "Override");
        WriteJson(Path.Combine(personal, "ApplicationConfig.json"), $$"""
            {
              // a hand edit may leave comments
              "UseCustomScreenshotsPath": true,
              "CustomScreenshotsPath": {{Json(Path.Combine(temp.Path, "Missing"))}},
              "CustomScreenshotsPath2": {{Json(fallback)}},
              "SaveImageSubFolderPattern": "",
              "SaveImageSubFolderPatternWindow": "%pn",
              "DefaultTaskSettings": {
                "OverrideScreenshotsFolder": true,
                "ScreenshotsFolder": {{Json(overrideRoot + @"\%y")}},
                "ImageSettings": { "ThumbnailName": "_thumb", },
              },
            }
            """);

        var found = ShareXLocator.Resolve(Inputs());
        Assert.Equal(
            [new ShareXFolderRule(fallback, ""), new ShareXFolderRule(fallback, "%pn"), new ShareXFolderRule(overrideRoot, "%y")],
            found.Folders);
        Assert.Equal("_thumb", found.ThumbnailSuffix);
        Assert.Equal([fallback, overrideRoot], found.WatchFolders);
    }

    [Fact]
    public void Resolve_CustomPathPrimaryAndDisabled()
    {
        var personal = Directory.CreateDirectory(Path.Combine(documents, "ShareX")).FullName;
        var primary = temp.Folder("Primary");
        var fallback = temp.Folder("Fallback");
        var config = Path.Combine(personal, "ApplicationConfig.json");
        WriteJson(config, $$"""{ "UseCustomScreenshotsPath": true, "CustomScreenshotsPath": {{Json(primary)}}, "CustomScreenshotsPath2": {{Json(fallback)}} }""");
        Assert.Equal(primary, ShareXLocator.Resolve(Inputs()).Folders.Single().Root);

        WriteJson(config, $$"""{ "UseCustomScreenshotsPath": false, "CustomScreenshotsPath": {{Json(primary)}} }""");
        Assert.Equal(Path.Combine(personal, "Screenshots"), ShareXLocator.Resolve(Inputs()).Folders.Single().Root);
    }

    [Fact]
    public void Resolve_HotkeyOverrides()
    {
        var personal = Directory.CreateDirectory(Path.Combine(documents, "ShareX")).FullName;
        var hotkeyRoot = Path.Combine(temp.Path, "Hotkey");
        WriteJson(Path.Combine(personal, "HotkeysConfig.json"), $$"""
            {
              "Hotkeys": [
                { "TaskSettings": { "OverrideScreenshotsFolder": true, "ScreenshotsFolder": {{Json(hotkeyRoot + @"\%y-%mo")}} } },
                { "TaskSettings": { "OverrideScreenshotsFolder": false, "ScreenshotsFolder": {{Json(Path.Combine(temp.Path, "NotUsed"))}} } },
                { "TaskSettings": { "OverrideScreenshotsFolder": true, "ScreenshotsFolder": "%y\\relative" } },
                "not an object"
              ]
            }
            """);
        var found = ShareXLocator.Resolve(Inputs());
        Assert.Equal([new ShareXFolderRule(Path.Combine(personal, "Screenshots"), "%y-%mo"), new ShareXFolderRule(hotkeyRoot, "%y-%mo")], found.Folders);

        var custom = Path.Combine(temp.Path, "custom-hotkeys.json");
        WriteJson(custom, $$"""{ "Hotkeys": [ { "TaskSettings": { "OverrideScreenshotsFolder": true, "ScreenshotsFolder": {{Json(Path.Combine(temp.Path, "Custom"))}} } } ] }""");
        WriteJson(Path.Combine(personal, "ApplicationConfig.json"), $$"""{ "CustomHotkeysConfigPath": {{Json(custom)}} }""");
        Assert.Equal(Path.Combine(temp.Path, "Custom"), ShareXLocator.Resolve(Inputs()).Folders[^1].Root);
    }

    [Fact]
    public void Resolve_BrokenJson_FallsBackToDefaults()
    {
        var personal = Directory.CreateDirectory(Path.Combine(documents, "ShareX")).FullName;
        File.WriteAllText(Path.Combine(personal, "ApplicationConfig.json"), "{ not json");
        File.WriteAllText(Path.Combine(personal, "HotkeysConfig.json"), "[1, 2");
        var found = ShareXLocator.Resolve(Inputs());
        Assert.True(found.IsInstalled);
        Assert.Equal([new ShareXFolderRule(Path.Combine(personal, "Screenshots"), "%y-%mo")], found.Folders);
    }

    [Fact]
    public void Resolve_ExpandsSpecialFolders()
    {
        var personal = Directory.CreateDirectory(Path.Combine(documents, "ShareX")).FullName;
        WriteJson(Path.Combine(personal, "ApplicationConfig.json"), """{ "UseCustomScreenshotsPath": true, "CustomScreenshotsPath": "%LocalApplicationData%\\BC-TEST-ShareX" }""");
        Assert.Equal(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BC-TEST-ShareX"),
            ShareXLocator.Resolve(Inputs()).Folders.Single().Root);
    }

    [Fact]
    public void Locate_OverrideVariable_ReplacesTheRealInstall()
    {
        var personal = temp.Folder("FakeShareX");
        var previous = Environment.GetEnvironmentVariable(ShareXLocator.PersonalFolderOverrideVariable);
        Environment.SetEnvironmentVariable(ShareXLocator.PersonalFolderOverrideVariable, personal);
        try
        {
            var found = ShareXLocator.Locate();
            Assert.True(found.IsInstalled);
            Assert.Null(found.ExecutablePath);
            Assert.Equal(personal, found.PersonalFolder);
        }
        finally
        {
            Environment.SetEnvironmentVariable(ShareXLocator.PersonalFolderOverrideVariable, previous);
        }
    }

    [Fact]
    public void IsScreenshotFile_FiltersByExtensionThumbnailAndFolder()
    {
        var shareX = new ShareXInstallation(true, null, temp.Path, [new ShareXFolderRule(@"C:\Shots", "%y-%mo")], "-thumbnail");
        Assert.True(shareX.IsScreenshotFile(@"C:\Shots\2026-09\Code_x1.PNG"));
        Assert.True(shareX.IsScreenshotFile(@"C:\Shots\2026-09\Code_x1.webp"));
        Assert.False(shareX.IsScreenshotFile(@"C:\Shots\2026-09\Code_x1-thumbnail.jpg"));
        Assert.False(shareX.IsScreenshotFile(@"C:\Shots\2026-09\Recording.mp4"));
        Assert.False(shareX.IsScreenshotFile(@"C:\Shots\Other\Code_x1.png"));
        Assert.False(ShareXInstallation.NotFound.IsScreenshotFile(@"C:\Shots\2026-09\Code_x1.png"));
    }

    private void CreateInstall()
    {
        Directory.CreateDirectory(install);
        File.WriteAllBytes(Path.Combine(install, "ShareX.exe"), []);
    }

    private ShareXLocatorInputs Inputs(string? installDirectory = null, string? registryPersonalPath = null) =>
        new(installDirectory, registryPersonalPath, documents, localAppData);

    private static string Json(string value) => System.Text.Json.JsonSerializer.Serialize(value);

    private static void WriteJson(string path, string json) => File.WriteAllText(path, json, new System.Text.UTF8Encoding(true));
}
