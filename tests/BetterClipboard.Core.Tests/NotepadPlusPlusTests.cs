using System.Text;
using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.NotepadPlusPlus;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Tests;

public sealed class NotepadPlusPlusTests
{
    private const string SessionXml =
        """
        <?xml version="1.0" encoding="UTF-8" ?>
        <NotepadPlus>
            <Session activeView="0">
                <mainView activeIndex="1">
                    <File firstVisibleLine="0" xOffset="0" scrollWidth="64" startPos="0" endPos="0" selMode="0" offset="0" wrapCount="1" lang="None (Normal Text)" encoding="-1" userReadOnly="no" filename="C:\BC-TEST\notes.md" backupFilePath="" originalFileLastModifTimestamp="1" originalFileLastModifTimestampHigh="2" tabColourId="-1" RTL="no" tabPinned="no" mapFirstVisibleDisplayLine="-1" />
                    <File encoding="-1" filename="new 3" backupFilePath="C:\Users\BC-TEST\AppData\Roaming\Notepad++\backup\new 3@2026-11-08_101530" />
                    <File encoding="1255" filename="Plans" untitleTabRenamed="yes" backupFilePath="C:\Users\BC-TEST\AppData\Roaming\Notepad++\backup\Plans@2026-11-07_090000">
                        <Mark line="3" />
                    </File>
                </mainView>
                <subView activeIndex="0">
                    <File encoding="-1" filename="\\server\share\BC-TEST.txt" backupFilePath="C:\Users\BC-TEST\AppData\Roaming\Notepad++\backup\BC-TEST.txt@2026-11-08_110000" />
                </subView>
            </Session>
        </NotepadPlus>
        """;

    [Fact]
    public void UnsavedTabs_AreTheOnesThatAreNoFile() => Assert.Equal(
        [
            new("new 3", @"C:\Users\BC-TEST\AppData\Roaming\Notepad++\backup\new 3@2026-11-08_101530", -1),
            new("Plans", @"C:\Users\BC-TEST\AppData\Roaming\Notepad++\backup\Plans@2026-11-07_090000", 1255),
        ],
        NotepadPlusPlusFiles.UnsavedTabs(Stream(SessionXml)));

    [Theory]
    [InlineData("<NotepadPlus><Session><mainView><File filename=\"new 1\"")]
    [InlineData("<NotepadPlus><GUIConfigs /></NotepadPlus>")]
    [InlineData("<?xml version=\"1.0\"?><!DOCTYPE x [<!ENTITY e \"boom\">]><NotepadPlus><Session/></NotepadPlus>")]
    [InlineData("")]
    public void UnsavedTabs_RefusesWhatIsNotASession(string xml) =>
        Assert.Throws<FormatException>(() => NotepadPlusPlusFiles.UnsavedTabs(Stream(xml)));

    [Theory]
    [InlineData("new 1", true)]
    [InlineData("nouveau 12", true)]
    [InlineData("חדש 3", true)]
    [InlineData("my notes.txt", true)]
    [InlineData(@"C:\a.txt", false)]
    [InlineData(@"\\server\share\a.txt", false)]
    [InlineData("C:", false)]
    [InlineData("", false)]
    public void IsUntitledName(string name, bool untitled) => Assert.Equal(untitled, NotepadPlusPlusFiles.IsUntitledName(name));

    [Theory]
    [InlineData("", true)]
    [InlineData("<GUIConfig name=\"RememberLastSession\">yes</GUIConfig><GUIConfig name=\"Backup\" action=\"0\" isSnapshotMode=\"yes\" snapshotBackupTiming=\"15000\" />", true)]
    [InlineData("<GUIConfig name=\"RememberLastSession\">no</GUIConfig><GUIConfig name=\"Backup\" isSnapshotMode=\"yes\" />", false)]
    [InlineData("<GUIConfig name=\"RememberLastSession\">yes</GUIConfig><GUIConfig name=\"Backup\" isSnapshotMode=\"no\" />", false)]
    public void KeepsUnsavedTabs(string settings, bool keeps) =>
        Assert.Equal(keeps, NotepadPlusPlusFiles.KeepsUnsavedTabs(Stream($"<NotepadPlus><GUIConfigs>{settings}</GUIConfigs></NotepadPlus>")));

    [Theory]
    [InlineData("new 3@2026-11-08_101530", "new 3")]
    [InlineData("a@b@2026-01-31_235959", "a@b")]
    [InlineData("notes.txt@2026-11-08_101530", "notes.txt")]
    [InlineData("new 3@2026-13-08_101530", null)]
    [InlineData("new 3@2026-11-08_1015", null)]
    [InlineData("@2026-11-08_101530", null)]
    [InlineData("new 3", null)]
    [InlineData("new 3@2026-11-08_101530.tmp", null)]
    public void Backup_Names(string fileName, string? tab)
    {
        bool parsed = NotepadPlusPlusBackup.TryParseName(fileName, out var name, out var stamp);
        Assert.Equal(tab is not null, parsed);
        if (tab is not null)
        {
            Assert.Equal(tab, name);
            Assert.Equal(17, stamp.Length);
        }
    }

    [Fact]
    public void Backup_DecodesEveryEncodingNotepadPlusPlusWrites()
    {
        const string Text = "BC-TEST שלום café";
        Assert.Equal(Text, NotepadPlusPlusBackup.DecodeText(Encoding.UTF8.GetBytes(Text), -1, 1252));
        Assert.Equal(Text, NotepadPlusPlusBackup.DecodeText([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes(Text)], -1, 1252));
        Assert.Equal(Text, NotepadPlusPlusBackup.DecodeText([0xFF, 0xFE, .. Encoding.Unicode.GetBytes(Text)], -1, 1252));
        Assert.Equal(Text, NotepadPlusPlusBackup.DecodeText([0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes(Text)], -1, 1252));

        var hebrew = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(1255)!;
        Assert.Equal("BC-TEST שלום", NotepadPlusPlusBackup.DecodeText(hebrew.GetBytes("BC-TEST שלום"), 1255, 1252));

        // Not UTF-8 and no code page in the session: the system's ANSI code page.
        var western = System.Text.CodePagesEncodingProvider.Instance.GetEncoding(1252)!;
        Assert.Equal("BC-TEST café", NotepadPlusPlusBackup.DecodeText(western.GetBytes("BC-TEST café"), -1, 1252));
        Assert.Equal(string.Empty, NotepadPlusPlusBackup.DecodeText([], -1, 1252));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Notepad++\\notepad++.exe\" \"C:\\BC-TEST\\a b.txt\"", "C:\\BC-TEST\\a b.txt")]
    [InlineData("\"C:\\Program Files\\Notepad++\\notepad++.exe\" -multiInst -nosession C:\\BC-TEST\\a.txt \"D:\\x y\\b.log\"", "C:\\BC-TEST\\a.txt|D:\\x y\\b.log")]
    [InlineData("\"C:\\Program Files\\Notepad++\\notepad++.exe\" -n42 -lpython C:\\BC-TEST\\script.py", "C:\\BC-TEST\\script.py")]
    [InlineData("\"C:\\Program Files\\Notepad++\\notepad++.exe\" -settingsDir=\"C:\\BC-TEST settings\" C:\\BC-TEST\\a.txt", "C:\\BC-TEST\\a.txt")]
    [InlineData("\"C:\\Program Files\\Notepad++\\notepad++.exe\" -notepadStyleCmdline -z \"C:\\WINDOWS\\system32\\NOTEPAD.EXE\" C:\\BC-TEST\\my folder\\my file.txt", "C:\\BC-TEST\\my folder\\my file.txt")]
    [InlineData("\"C:\\Program Files\\Notepad++\\notepad++.exe\" -openSession C:\\BC-TEST\\session.xml", "")]
    [InlineData("\"C:\\Program Files\\Notepad++\\notepad++.exe\" -quickPrint C:\\BC-TEST\\a.txt", "")]
    [InlineData("\"C:\\Program Files\\Notepad++\\notepad++.exe\" -notepadStyleCmdline /p C:\\BC-TEST\\a.txt", "")]
    [InlineData("\"C:\\Program Files\\Notepad++\\notepad++.exe\" relative.txt \"\\\\server\\share\\BC-TEST.txt\"", "\\\\server\\share\\BC-TEST.txt")]
    [InlineData("C:\\npp\\notepad++.exe C:\\BC-TEST\\a.txt c:\\bc-test\\A.TXT", "C:\\BC-TEST\\a.txt")]
    [InlineData("\"C:\\Program Files\\Notepad++\\notepad++.exe\"", "")]
    [InlineData("", "")]
    public void CommandLine_FilesToOpen(string commandLine, string expected) =>
        Assert.Equal(expected.Length == 0 ? [] : expected.Split('|'), NotepadPlusPlusCommandLine.FilesToOpen(commandLine));

    [Fact]
    public void Tracker_BaselineAndStartupFiles()
    {
        var paths = new Dictionary<long, string?> { [1] = @"C:\BC-TEST\restored.txt", [2] = "new 1", [3] = @"C:\BC-TEST\clicked.txt" };
        var tracker = new NotepadPlusPlusOpenTracker([@"C:\BC-TEST\clicked.txt"]);
        Assert.Empty(tracker.Observe([1, 2], 1, windowVisible: false, id => paths[id]));
        Assert.False(tracker.HasBaseline);

        Assert.Equal([@"C:\BC-TEST\clicked.txt"], tracker.Observe([1, 2, 3], 3, windowVisible: true, id => paths[id]));
        Assert.True(tracker.HasBaseline);
    }

    [Fact]
    public void Tracker_OpeningsAfterTheBaseline()
    {
        var paths = new Dictionary<long, string?> { [1] = @"C:\BC-TEST\a.txt", [2] = @"C:\BC-TEST\b.txt" };
        int reads = 0;
        string? Resolve(long id)
        {
            reads++;
            return paths.GetValueOrDefault(id);
        }

        var tracker = new NotepadPlusPlusOpenTracker([]);
        Assert.Empty(tracker.Observe([1, 2], 1, true, Resolve));

        paths[3] = @"C:\BC-TEST\c.txt";
        paths[4] = "new 2";
        Assert.Equal([@"C:\BC-TEST\c.txt"], tracker.Observe([1, 2, 3, 4], 3, true, Resolve));

        // Switching to b: its path is read again (it is in front) but nothing changed.
        reads = 0;
        Assert.Empty(tracker.Observe([1, 2, 3, 4], 2, true, Resolve));
        Assert.Equal(1, reads);

        // "new 2" saved as a file.
        paths[4] = @"C:\BC-TEST\saved.txt";
        Assert.Equal([@"C:\BC-TEST\saved.txt"], tracker.Observe([1, 2, 3, 4], 4, true, Resolve));

        // a closed, then opened again at the same address.
        Assert.Empty(tracker.Observe([2, 3, 4], 2, true, Resolve));
        Assert.Equal([@"C:\BC-TEST\a.txt"], tracker.Observe([1, 2, 3, 4], 1, true, Resolve));

        // Several at once, one of them cloned into the second view (its id twice).
        paths[5] = @"C:\BC-TEST\e.txt";
        paths[6] = @"C:\BC-TEST\f.txt";
        Assert.Equal([@"C:\BC-TEST\e.txt", @"C:\BC-TEST\f.txt"], tracker.Observe([1, 2, 3, 4, 5, 6, 5], 6, true, Resolve));
    }

    [Fact]
    public void Captures_CarryOriginSourceAndTitle()
    {
        var tab = NotepadPlusPlusSources.TabCapture("BC-TEST\nline two\n", "new 3", TestData.Now, @"C:\npp\notepad++.exe");
        Assert.Equal(ClipOrigin.NotepadPlusPlusTab, tab.Origin);
        Assert.Equal("new 3", tab.SourceTitle);
        Assert.Equal("notepad++", tab.Source!.ProcessName);
        Assert.Equal(TestData.Now, tab.CapturedAtUtc);
        Assert.Equal("BC-TEST\nline two\n", Content.UnicodeTextCodec.Decode(tab.Find(ClipFormatNames.UnicodeText)!.Data));

        var file = NotepadPlusPlusSources.FileCapture(@"C:\BC-TEST\a.txt", TestData.Now, null);
        Assert.Equal(ClipOrigin.NotepadPlusPlusFile, file.Origin);
        Assert.Equal(NotepadPlusPlusSources.DisplayName, file.Source!.DisplayName);
        Assert.Throws<ArgumentException>(() => NotepadPlusPlusSources.FileCapture(" ", TestData.Now, null));
    }

    [Fact]
    public void CommandLine_FilterAndOrigins()
    {
        foreach (var name in new[] { "notepad++", "NPP", "notepadpp" })
        {
            Assert.True(CliCommandProcessor.TryParseFilter(name, out var filter));
            Assert.Equal(ClipFilter.NotepadPlusPlus, filter);
        }

        var tab = CliCommandProcessor.ToItem(new ClipEntry { Origin = ClipOrigin.NotepadPlusPlusTab, SourceTitle = "new 3", EditedUtc = TestData.Now });
        Assert.Equal("notepad++-tab", tab.Origin);
        Assert.Equal("new 3", tab.SourceTitle);
        Assert.Equal(TestData.Now, tab.Edited);
        Assert.Equal("notepad++-file", CliCommandProcessor.ToItem(new ClipEntry { Origin = ClipOrigin.NotepadPlusPlusFile }).Origin);
    }

    private static MemoryStream Stream(string text) => new(Encoding.UTF8.GetBytes(text));
}
