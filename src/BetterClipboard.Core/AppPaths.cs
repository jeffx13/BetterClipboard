using System.Security.Cryptography;
using System.Text;

namespace BetterClipboard.Core;

/// <summary>Where the app keeps its files. Never holds clipboard content outside <see cref="StoresDirectory"/>.</summary>
public sealed class AppPaths
{
    /// <summary>Points a test or development copy at a folder of its own; it then never meets the installed app.</summary>
    private const string DataDirectoryVariable = "BETTERCLIPBOARD_DATA_DIR";

    public const string DefaultInstanceName = "BetterClipboard";

    public AppPaths(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        DataDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory));
    }

    public static string DefaultDataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterClipboard");

    public string DataDirectory { get; }

    /// <summary>Tells copies with a data folder of their own apart; null for the installed app.</summary>
    public string? InstanceScope => string.Equals(DataDirectory, DefaultDataDirectory, StringComparison.OrdinalIgnoreCase)
        ? null
        : "dir-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(DataDirectory.ToUpperInvariant())).AsSpan(0, 6));

    public string InstanceName => InstanceScope is { } scope ? $"{DefaultInstanceName}.{scope}" : DefaultInstanceName;

    private string StoresDirectory => Path.Combine(DataDirectory, "stores");

    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    public static AppPaths ResolveDefault() =>
        new(Environment.GetEnvironmentVariable(DataDirectoryVariable) is { } folder && !string.IsNullOrWhiteSpace(folder) ? folder : DefaultDataDirectory);

    public string StoreDirectory(Guid storeId) => Path.Combine(StoresDirectory, storeId.ToString("D"));

    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogDirectory);
    }
}
