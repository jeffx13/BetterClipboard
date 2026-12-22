using System.Globalization;
using System.Text;
using System.Text.Json;
using BetterClipboard.Core.Diagnostics;

namespace BetterClipboard.Windows.Import;

public sealed record WindowsPinnedFormat(string Name, byte[] Data);

public sealed record WindowsPinnedItem(string Id, DateTimeOffset Timestamp, IReadOnlyList<WindowsPinnedFormat> Formats);

/// <summary>
/// The pinned items of Win+V, which Windows keeps in files. Nobody documents their format and any update may change it, so what
/// cannot be read is skipped.
/// </summary>
public sealed class WindowsPinnedStore
{
    public WindowsPinnedStore(string? rootPath = null)
    {
        RootPath = rootPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Clipboard", "Pinned");
    }

    public string RootPath { get; }

    public IReadOnlyList<WindowsPinnedItem> ReadItems()
    {
        var items = new List<WindowsPinnedItem>();
        foreach (var (id, timestamp, folder) in EnumerateItemFolders())
        {
            var formats = ReadFormats(folder);
            if (formats.Count > 0)
            {
                items.Add(new WindowsPinnedItem(id, timestamp, formats));
            }
        }

        return items;
    }

    private IEnumerable<(string Id, DateTimeOffset Timestamp, string Folder)> EnumerateItemFolders()
    {
        if (!Directory.Exists(RootPath))
        {
            yield break;
        }

        foreach (var store in Directory.EnumerateDirectories(RootPath))
        {
            var metadataPath = Path.Combine(store, "metadata.json");
            if (!File.Exists(metadataPath))
            {
                continue;
            }

            JsonDocument? document = null;
            try
            {
                // File.ReadAllText honors the UTF-16LE BOM Windows writes.
                document = JsonDocument.Parse(File.ReadAllText(metadataPath));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Unreadable Windows pinned-store metadata: {ex.Message}");
            }

            if (document is null)
            {
                continue;
            }

            using (document)
            {
                if (!document.RootElement.TryGetProperty("items", out var itemsElement) || itemsElement.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                foreach (var item in itemsElement.EnumerateObject())
                {
                    var folder = Path.Combine(store, item.Name);
                    if (!Directory.Exists(folder))
                    {
                        continue;
                    }

                    var timestamp = item.Value.ValueKind == JsonValueKind.Object &&
                                    item.Value.TryGetProperty("timestamp", out var ts) &&
                                    DateTimeOffset.TryParse(ts.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
                        ? parsed.ToUniversalTime()
                        : new DateTimeOffset(Directory.GetCreationTimeUtc(folder), TimeSpan.Zero);
                    yield return (item.Name, timestamp, folder);
                }
            }
        }
    }

    private static List<WindowsPinnedFormat> ReadFormats(string folder)
    {
        var formats = new List<WindowsPinnedFormat>();
        var metadataPath = Path.Combine(folder, "metadata.json");
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(metadataPath));
            if (!document.RootElement.TryGetProperty("formatMetadata", out var formatMetadata) || formatMetadata.ValueKind != JsonValueKind.Object)
            {
                return formats;
            }

            foreach (var format in formatMetadata.EnumerateObject())
            {
                var file = FindFormatFile(folder, format.Name);
                if (file is null)
                {
                    continue;
                }

                bool encrypted = format.Value.TryGetProperty("isEncrypted", out var enc) && enc.ValueKind == JsonValueKind.True;
                try
                {
                    var raw = File.ReadAllBytes(file);
                    formats.Add(new WindowsPinnedFormat(format.Name, encrypted ? DpapiNg.Unprotect(raw) : raw));
                }
                catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
                {
                    AppLog.Warn($"Could not read pinned format '{format.Name}': {ex.Message}");
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Unreadable pinned item metadata: {ex.Message}");
        }

        return formats;
    }

    /// <summary>Files are named by the Base64 of the format's name, with other characters where a file name allows none.</summary>
    /// <returns>Null when there is none.</returns>
    private static string? FindFormatFile(string folder, string formatName)
    {
        var standard = Convert.ToBase64String(Encoding.UTF8.GetBytes(formatName));
        var urlSafe = standard.Replace('+', '-').Replace('/', '_');
        foreach (var candidate in new[] { standard, urlSafe, urlSafe.TrimEnd('=') })
        {
            var path = Path.Combine(folder, candidate);
            if (candidate.IndexOfAny(Path.GetInvalidFileNameChars()) < 0 && File.Exists(path))
            {
                return path;
            }
        }

        return null;
    }
}
