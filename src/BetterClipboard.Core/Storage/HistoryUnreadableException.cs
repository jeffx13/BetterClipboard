namespace BetterClipboard.Core.Storage;

/// <summary>The history file or its key cannot be used on this PC, for good.</summary>
public sealed class HistoryUnreadableException(string message, Exception? innerException = null) : Exception(message, innerException);
