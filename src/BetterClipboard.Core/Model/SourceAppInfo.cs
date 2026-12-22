namespace BetterClipboard.Core.Model;

/// <summary>A best guess: programs that copy through a helper or without owning the clipboard are told wrong, or not at all.</summary>
/// <param name="ExecutablePath">Null for protected processes.</param>
public sealed record SourceAppInfo(string ProcessName, string? ExecutablePath, string DisplayName);
