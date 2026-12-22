using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace BetterClipboard.Core.NotepadPlusPlus;

/// <param name="Encoding">-1 for Unicode, else a code page.</param>
public sealed record NotepadPlusPlusTab(string Name, string BackupPath, int Encoding);

/// <summary>What Notepad++ writes down for itself: its session.xml and config.xml.</summary>
public static class NotepadPlusPlusFiles
{
    private const long MaxCharacters = 16 * 1024 * 1024;

    /// <summary>The tabs of a session.xml that were never saved as a file.</summary>
    /// <exception cref="FormatException">Not a session, or half written: Notepad++ writes the file in place, and the next change brings another look.</exception>
    public static IReadOnlyList<NotepadPlusPlusTab> UnsavedTabs(Stream session)
    {
        var tabs = Load(session).Element("Session") ?? throw new FormatException("This is not a session of Notepad++.");
        return [.. tabs.Elements("mainView").Concat(tabs.Elements("subView")).Elements("File")
            .Select(file => new NotepadPlusPlusTab(
                (string?)file.Attribute("filename") ?? string.Empty,
                (string?)file.Attribute("backupFilePath") ?? string.Empty,
                int.TryParse((string?)file.Attribute("encoding"), NumberStyles.Integer, CultureInfo.InvariantCulture, out int encoding) ? encoding : -1))
            .Where(tab => IsUntitledName(tab.Name) && Path.IsPathFullyQualified(tab.BackupPath))];
    }

    /// <summary>Whether Notepad++ keeps the texts of unsaved tabs, by its config.xml: unless one of two settings says no.</summary>
    /// <exception cref="FormatException">Not a config, or half written.</exception>
    public static bool KeepsUnsavedTabs(Stream config)
    {
        var settings = Load(config).Descendants("GUIConfig").ToLookup(setting => (string?)setting.Attribute("name"));
        return !IsNo(settings["RememberLastSession"].FirstOrDefault()?.Value)
            && !IsNo((string?)settings["Backup"].FirstOrDefault()?.Attribute("isSnapshotMode"));
    }

    /// <summary>A tab that is no file yet has a name without a folder: "new 1", or one the user gave it.</summary>
    public static bool IsUntitledName(string name) =>
        !string.IsNullOrEmpty(name) && name.IndexOfAny(['\\', '/']) < 0 && !(name.Length >= 2 && name[1] == ':');

    private static bool IsNo(string? value) => string.Equals(value?.Trim(), "no", StringComparison.OrdinalIgnoreCase);

    private static XElement Load(Stream stream)
    {
        try
        {
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, MaxCharactersInDocument = MaxCharacters });
            return XElement.Load(reader);
        }
        catch (XmlException ex)
        {
            throw new FormatException("Notepad++'s file is not whole.", ex);
        }
    }
}
