namespace BetterClipboard.Core.Everything;

/// <summary>Inside double quotes Everything takes every character of a name as it is, and no name holds a quote.</summary>
public static class EverythingQuery
{
    /// <summary>The files opened in Everything whose path holds every word.</summary>
    public static string Picks(string? searchText) => string.Concat(
        (searchText ?? string.Empty).Replace("\"", string.Empty, StringComparison.Ordinal)
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(word => $" path:\"{word}\"")
            .Prepend("runcount:"));

    /// <summary>What Everything has to be started or told with to show one file.</summary>
    public static string ShowCommandLine(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string name = path.Length > 3 ? path.TrimEnd('\\', '/') : path;

        // The rules of Windows' command lines: quotes inside an argument are escaped, and backslashes before one doubled.
        string doubled = name.EndsWith('\\') ? "\\" : string.Empty;
        return $"-s \"\\\"{name}{doubled}\\\"\"";
    }
}
