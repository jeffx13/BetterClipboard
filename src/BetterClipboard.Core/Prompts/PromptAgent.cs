using BetterClipboard.Core.Model;

namespace BetterClipboard.Core.Prompts;

/// <summary>Stored as numbers: append only, never renumber.</summary>
public enum PromptAgent
{
    ClaudeCode = 1,

    Codex = 2,
}

/// <summary>Stored as numbers: append only, never renumber.</summary>
public enum PromptSourceKind
{
    ClaudeHistory = 1,

    CodexHistory = 2,

    CodexRollout = 3,
}

/// <summary>
/// The names say which tab an item belongs to. A copy made in a terminal carries the terminal's name, so only prompts kept from a
/// tab have these.
/// </summary>
public static class PromptAgents
{
    public const string ClaudeCodeName = "Claude Code";

    public const string CodexName = "Codex";

    public static string NameOf(PromptAgent agent) => agent == PromptAgent.Codex ? CodexName : ClaudeCodeName;

    public static string WireName(PromptAgent agent) => agent == PromptAgent.Codex ? "codex" : "claude";

    public static bool TryParse(string? name, out PromptAgent agent)
    {
        switch ((name ?? string.Empty).Trim().ToLowerInvariant())
        {
            case "claude" or "claude-code" or "claudecode" or "cc":
                agent = PromptAgent.ClaudeCode;
                return true;
            case "codex":
                agent = PromptAgent.Codex;
                return true;
            default:
                agent = default;
                return false;
        }
    }

    public static SourceAppInfo SourceOf(PromptAgent agent) => agent == PromptAgent.Codex
        ? new SourceAppInfo("codex", null, CodexName)
        : new SourceAppInfo("claude", null, ClaudeCodeName);

    public static ClipOrigin OriginOf(PromptAgent agent) => agent == PromptAgent.Codex ? ClipOrigin.Codex : ClipOrigin.ClaudeCode;

    public static PromptAgent AgentOf(PromptSourceKind source) => source == PromptSourceKind.ClaudeHistory ? PromptAgent.ClaudeCode : PromptAgent.Codex;
}
