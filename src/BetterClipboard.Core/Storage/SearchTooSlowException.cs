namespace BetterClipboard.Core.Storage;

/// <summary>A pattern that never comes to an end, like (a+)+b against many a's.</summary>
public sealed class SearchTooSlowException : TimeoutException
{
    public SearchTooSlowException(string pattern, Exception? innerException = null)
        : base($"The regular expression took longer than {SearchMatcher.MatchTimeout.TotalMilliseconds:0} ms on one item.", innerException)
    {
        Pattern = pattern;
    }

    public string Pattern { get; }
}
