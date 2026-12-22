using BetterClipboard.Core.Prompts;

namespace BetterClipboard.Windows.Integrations;

/// <summary>A file of Claude Code or Codex that holds prompts.</summary>
public sealed record AgentFile(string Path, PromptSourceKind Kind, string Key, bool Compressed);

public sealed record AgentWatch(string Folder, bool Recursive, string Filter);

/// <summary>Where one agent keeps its prompts and how a line of them is read.</summary>
public abstract class AgentPromptSource
{
    protected AgentPromptSource(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    public abstract PromptAgent Agent { get; }

    public string Root { get; }

    public abstract IReadOnlyList<AgentWatch> Watches { get; }

    public virtual bool HasData()
    {
        try
        {
            return EnumerateFiles().Any();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public abstract IEnumerable<AgentFile> EnumerateFiles();

    /// <returns>Null when it is none of its files.</returns>
    public abstract AgentFile? Classify(string path);

    /// <param name="thread">The thread of a session file; null for a history.</param>
    /// <returns>Null when the line holds no prompt.</returns>
    public abstract AgentPrompt? ParseLine(AgentFile file, ReadOnlySpan<byte> line, CodexThread? thread);

    /// <summary>A folder set for tests first, so that they never read the user's own files.</summary>
    protected static string ResolveRoot(string overrideVariable, string agentVariable, string defaultFolderName)
    {
        foreach (var variable in new[] { overrideVariable, agentVariable })
        {
            var value = Environment.GetEnvironmentVariable(variable);
            if (!string.IsNullOrWhiteSpace(value))
            {
                return Environment.ExpandEnvironmentVariables(value.Trim());
            }
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), defaultFolderName);
    }

    protected static bool IsDirectlyIn(string path, string folder) =>
        string.Equals(Path.TrimEndingDirectorySeparator(Path.GetDirectoryName(path) ?? string.Empty), Path.TrimEndingDirectorySeparator(folder), StringComparison.OrdinalIgnoreCase);

    protected static bool IsBelow(string path, string folder) =>
        path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
}

public sealed class ClaudeCodePromptSource : AgentPromptSource
{
    public const string FolderVariable = "BETTERCLIPBOARD_CLAUDE_DIR";

    public const string AgentVariable = "CLAUDE_CONFIG_DIR";

    public ClaudeCodePromptSource(string? root = null)
        : base(root ?? ResolveRoot(FolderVariable, AgentVariable, ".claude"))
    {
        HistoryPath = Path.Combine(Root, ClaudeCodeHistory.FileName);
    }

    public override PromptAgent Agent => PromptAgent.ClaudeCode;

    public string HistoryPath { get; }

    public override IReadOnlyList<AgentWatch> Watches => [new AgentWatch(Root, Recursive: false, ClaudeCodeHistory.FileName)];

    public override IEnumerable<AgentFile> EnumerateFiles()
    {
        if (File.Exists(HistoryPath))
        {
            yield return new AgentFile(HistoryPath, PromptSourceKind.ClaudeHistory, ClaudeCodeHistory.FileName, Compressed: false);
        }
    }

    public override AgentFile? Classify(string path) =>
        string.Equals(Path.GetFullPath(path), HistoryPath, StringComparison.OrdinalIgnoreCase)
            ? new AgentFile(HistoryPath, PromptSourceKind.ClaudeHistory, ClaudeCodeHistory.FileName, Compressed: false)
            : null;

    public override AgentPrompt? ParseLine(AgentFile file, ReadOnlySpan<byte> line, CodexThread? thread) =>
        ClaudeCodeHistory.Parse(line, hash => PromptFileAccess.ReadPaste(Root, hash));
}

public sealed class CodexPromptSource : AgentPromptSource
{
    public const string FolderVariable = "BETTERCLIPBOARD_CODEX_DIR";

    public const string AgentVariable = "CODEX_HOME";

    public CodexPromptSource(string? root = null)
        : base(root ?? ResolveRoot(FolderVariable, AgentVariable, ".codex"))
    {
        HistoryPath = Path.Combine(Root, CodexSessions.HistoryFileName);
        SessionsPath = Path.Combine(Root, CodexSessions.SessionsFolder);
        ArchivedPath = Path.Combine(Root, CodexSessions.ArchivedSessionsFolder);
    }

    public override PromptAgent Agent => PromptAgent.Codex;

    public string HistoryPath { get; }

    private string SessionsPath { get; }

    private string ArchivedPath { get; }

    public override IReadOnlyList<AgentWatch> Watches =>
    [
        new AgentWatch(Root, Recursive: false, CodexSessions.HistoryFileName),
        new AgentWatch(SessionsPath, Recursive: true, "rollout-*"),
        new AgentWatch(ArchivedPath, Recursive: false, "rollout-*"),
    ];

    public override IEnumerable<AgentFile> EnumerateFiles()
    {
        // Oldest first (the name starts with the thread's start time), so a first import archives prompts in time order.
        var sessions = new Dictionary<string, AgentFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, recursive) in new[] { (SessionsPath, true), (ArchivedPath, false) })
        {
            if (!Directory.Exists(folder))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(folder, "rollout-*", recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly))
            {
                if (ToSessionFile(path) is not { } file)
                {
                    continue;
                }

                // During compression or decompression both forms exist for a moment: the plain file is the live one.
                if (!sessions.TryGetValue(file.Key, out var known) || (known.Compressed && !file.Compressed))
                {
                    sessions[file.Key] = file;
                }
            }
        }

        foreach (var file in sessions.Values.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
        {
            yield return file;
        }

        // Last: its prompts merge into their session file records, which then already exist (either order works).
        if (File.Exists(HistoryPath))
        {
            yield return new AgentFile(HistoryPath, PromptSourceKind.CodexHistory, CodexSessions.HistoryFileName, Compressed: false);
        }
    }

    public override bool HasData()
    {
        try
        {
            return File.Exists(HistoryPath)
                || (Directory.Exists(SessionsPath) && Directory.EnumerateFiles(SessionsPath, "rollout-*", SearchOption.AllDirectories).Any(p => CodexSessions.IsSessionFileName(Path.GetFileName(p))))
                || (Directory.Exists(ArchivedPath) && Directory.EnumerateFiles(ArchivedPath, "rollout-*").Any(p => CodexSessions.IsSessionFileName(Path.GetFileName(p))));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public override AgentFile? Classify(string path)
    {
        var full = Path.GetFullPath(path);
        if (string.Equals(full, HistoryPath, StringComparison.OrdinalIgnoreCase))
        {
            return new AgentFile(HistoryPath, PromptSourceKind.CodexHistory, CodexSessions.HistoryFileName, Compressed: false);
        }

        return IsBelow(full, SessionsPath) || IsDirectlyIn(full, ArchivedPath) ? ToSessionFile(full) : null;
    }

    public override AgentPrompt? ParseLine(AgentFile file, ReadOnlySpan<byte> line, CodexThread? thread) => file.Kind == PromptSourceKind.CodexHistory
        ? CodexSessions.ParseHistoryLine(line)
        : thread is null ? null : CodexSessions.ParseSessionLine(line, thread);

    private static AgentFile? ToSessionFile(string path)
    {
        var name = Path.GetFileName(path);
        return CodexSessions.IsSessionFileName(name)
            ? new AgentFile(path, PromptSourceKind.CodexRollout, CodexSessions.CanonicalName(name),
                name.EndsWith(CodexSessions.CompressedSuffix, StringComparison.OrdinalIgnoreCase))
            : null;
    }
}
