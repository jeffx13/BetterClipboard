namespace BetterClipboard.Core.Storage;

public sealed class SearchPatternException : ArgumentException
{
    /// <param name="offset">-1 when unknown.</param>
    public SearchPatternException(string pattern, string reason, int offset, Exception? innerException = null)
        : base($"Not a valid regular expression: {reason}", innerException)
    {
        Pattern = pattern;
        Reason = reason;
        Offset = offset;
    }

    public string Pattern { get; }

    public string Reason { get; }

    public int Offset { get; }
}
