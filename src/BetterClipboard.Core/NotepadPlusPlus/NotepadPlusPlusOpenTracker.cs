namespace BetterClipboard.Core.NotepadPlusPlus;

/// <summary>Which files one running Notepad++ has just opened, from the documents it reports.</summary>
public sealed class NotepadPlusPlusOpenTracker
{
    private readonly Dictionary<long, string?> known = [];

    private readonly HashSet<string> startupFiles;

    private bool hasBaseline;

    public NotepadPlusPlusOpenTracker(IEnumerable<string> startupFiles)
    {
        this.startupFiles = new HashSet<string>(startupFiles.Select(Normalize), StringComparer.OrdinalIgnoreCase);
    }

    public bool HasBaseline => hasBaseline;

    /// <param name="resolvePath">Null when the document is gone.</param>
    public IReadOnlyList<string> Observe(IReadOnlyList<long> bufferIds, long currentId, bool windowVisible, Func<long, string?> resolvePath)
    {
        if (!windowVisible && !hasBaseline)
        {
            // The session is still loading (or Notepad++ starts in the tray): nothing is learned yet.
            return [];
        }

        var opened = new List<string>();
        var seenNow = new HashSet<long>();
        bool takingBaseline = !hasBaseline;
        foreach (var id in bufferIds)
        {
            if (id == 0 || !seenNow.Add(id))
            {
                continue;
            }

            bool isNew = !known.TryGetValue(id, out var previousPath);
            if (!isNew && id != currentId)
            {
                // A document seen before and not in front: no need to read its path again.
                continue;
            }

            var path = FileOrNull(resolvePath(id));
            known[id] = path;
            if (path is null)
            {
                continue;
            }

            if (takingBaseline)
            {
                // Restored from the session: opened only when the process was started to open it.
                if (startupFiles.Remove(Normalize(path)))
                {
                    AddOnce(opened, path);
                }
            }
            else if (isNew || !string.Equals(previousPath, path, StringComparison.OrdinalIgnoreCase))
            {
                AddOnce(opened, path);
            }
        }

        // Documents closed since the previous look are forgotten, so a later document at the same address counts as new.
        foreach (var gone in known.Keys.Where(id => !seenNow.Contains(id)).ToList())
        {
            known.Remove(gone);
        }

        hasBaseline = true;
        return opened;
    }

    /// <summary>Switching tabs changes the title every time, and a full look costs hundreds of messages with hundreds of tabs open.</summary>
    /// <returns>Null when a full look is needed.</returns>
    public IReadOnlyList<string>? ObserveFront(long currentId, Func<long, string?> resolvePath)
    {
        if (!hasBaseline || currentId == 0 || !known.TryGetValue(currentId, out var previousPath))
        {
            return null;
        }

        var path = FileOrNull(resolvePath(currentId));
        known[currentId] = path;
        return path is not null && !string.Equals(previousPath, path, StringComparison.OrdinalIgnoreCase) ? [path] : [];
    }

    private static string? FileOrNull(string? path) =>
        string.IsNullOrWhiteSpace(path) || NotepadPlusPlusFiles.IsUntitledName(path) || !Path.IsPathFullyQualified(path) ? null : path;

    private static string Normalize(string path) => path.Trim().TrimEnd('\\', '/');

    private static void AddOnce(List<string> list, string path)
    {
        if (!list.Exists(p => string.Equals(p, path, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(path);
        }
    }
}
