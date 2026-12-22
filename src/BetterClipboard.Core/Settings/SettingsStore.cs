using System.Text.Json;
using BetterClipboard.Core.Diagnostics;

namespace BetterClipboard.Core.Settings;

/// <summary>settings.json: read once at the start, written whole on every change.</summary>
public sealed class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly Lock gate = new();
    private AppSettings current = new();
    private bool unreadable;

    public SettingsStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        FilePath = path;
    }

    public event EventHandler<AppSettings>? Changed;

    public string FilePath { get; }

    /// <summary>Why the last change is not on disk and only applies until the app closes; null when it is.</summary>
    public string? SaveProblem { get; private set; }

    public AppSettings Current => Volatile.Read(ref current);

    public AppSettings Load()
    {
        AppSettings loaded;
        try
        {
            loaded = BusyFile.Read(() => Read(FilePath));
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException)
        {
            AppLog.Warn($"The settings file is damaged ({ex.Message}); it is set aside and the usual settings apply.");
            SetAside();
            loaded = new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The file may be fine: writing the usual settings over it would lose it.
            AppLog.Warn($"The settings file cannot be read ({ex.Message}); the usual settings apply and are not saved.");
            unreadable = true;
            loaded = new AppSettings();
        }

        Volatile.Write(ref current, loaded.Normalize());
        return Current;
    }

    /// <summary>The settings as another process sees them; null when the file cannot be read.</summary>
    public static AppSettings? TryReadSnapshot(string path)
    {
        try
        {
            return Read(path).Normalize();
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public AppSettings Update(Func<AppSettings, AppSettings> mutate)
    {
        AppSettings next;
        lock (gate)
        {
            next = mutate(Current).Normalize();
            Volatile.Write(ref current, next);
            try
            {
                Save(next);
                SaveProblem = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLog.Warn($"Saving the settings failed: {ex.Message}");
                SaveProblem = ex.Message;
            }
        }

        Changed?.Invoke(this, next);
        return next;
    }

    private static AppSettings Read(string path)
    {
        if (!File.Exists(path))
        {
            return new AppSettings();
        }

        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return JsonSerializer.Deserialize<AppSettings>(stream, JsonOptions) ?? new AppSettings();
    }

    private void Save(AppSettings settings)
    {
        if (unreadable)
        {
            throw new IOException("The settings file could not be read at the start.");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string temp = FilePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(temp, FilePath, overwrite: true);
    }

    private void SetAside()
    {
        try
        {
            File.Move(FilePath, $"{FilePath}.corrupt-{DateTime.UtcNow:yyyyMMddHHmmss}", overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLog.Warn($"Setting the damaged settings file aside failed: {ex.Message}");
        }
    }
}
