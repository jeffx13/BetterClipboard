namespace BetterClipboard.Core.Model;

/// <summary>The bytes exactly as the clipboard held them.</summary>
public sealed record ClipFormatData(string Name, byte[] Data);
