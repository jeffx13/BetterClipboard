using System.Security.Cryptography;
using System.Text;

namespace BetterClipboard.Core;

/// <summary>Where the app keeps its files. Never holds clipboard content outside <see cref="StoresDirectory"/>.</summary>
public sealed class AppPaths
{
    /// <summary>Points a test or development copy at a folder of its own; it then never meets the installed app.</summary>
    private const string DataDirectoryVariable = "BETTERCLIPBOARD_DATA_DIR";

    public const string DefaultInstanceName = "BetterClipboard";

    /// <summary>A folder of this name beside the program holds everything, so that nothing is left outside the program's own folder.</summary>
    private const string PortableFolderName = "data";

    public AppPaths(string dataDirectory)
        : this(dataDirectory, portableDirectory: null)
    {
    }

    private AppPaths(string dataDirectory, string? portableDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        DataDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataDirectory));

        // By where the links lead: Scoop reaches one data folder by three names, and two apps must never share a history.
        string real = FollowLinks(DataDirectory);
        bool isInstalledApp = Same(real, FollowLinks(DefaultDataDirectory)) || (portableDirectory is not null && Same(real, FollowLinks(portableDirectory)));
        InstanceScope = isInstalledApp
            ? null
            : "dir-" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(real.ToUpperInvariant())).AsSpan(0, 6));
    }

    public static string DefaultDataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BetterClipboard");

    public string DataDirectory { get; }

    /// <summary>Tells copies with a data folder of their own apart; null for the installed app.</summary>
    public string? InstanceScope { get; }

    public string InstanceName => InstanceScope is { } scope ? $"{DefaultInstanceName}.{scope}" : DefaultInstanceName;

    private string StoresDirectory => Path.Combine(DataDirectory, "stores");

    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    public string LogDirectory => Path.Combine(DataDirectory, "logs");

    public static AppPaths ResolveDefault() => Resolve(Environment.GetEnvironmentVariable(DataDirectoryVariable), AppContext.BaseDirectory);

    /// <summary>The folder asked for, else "data" beside the program if it is there, else the one in the user's profile.</summary>
    public static AppPaths Resolve(string? ownDirectory, string programDirectory)
    {
        string portable = Path.Combine(Path.GetFullPath(programDirectory), PortableFolderName);
        string directory = !string.IsNullOrWhiteSpace(ownDirectory) ? ownDirectory : Directory.Exists(portable) ? portable : DefaultDataDirectory;
        return new AppPaths(directory, portable);
    }

    public string StoreDirectory(Guid storeId) => Path.Combine(StoresDirectory, storeId.ToString("D"));

    public void EnsureCreated()
    {
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(LogDirectory);
    }

    private static bool Same(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private static string FollowLinks(string directory)
    {
        string path = Path.GetPathRoot(directory)!;
        foreach (string name in directory[path.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            path = Path.Combine(path, name);
            try
            {
                path = Directory.Exists(path) ? Directory.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path : path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // A link that cannot be read counts as the folder it stands for.
            }
        }

        return path;
    }
}
