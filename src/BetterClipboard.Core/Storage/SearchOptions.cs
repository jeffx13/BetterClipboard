namespace BetterClipboard.Core.Storage;

[Flags]
public enum SearchOptions
{
    None = 0,

    /// <summary>"Aa"</summary>
    MatchCase = 1,

    /// <summary>"W": "log" is found in "log.txt", not in "login" or "my_log".</summary>
    WholeWord = 2,

    /// <summary>".*": one regular expression instead of words.</summary>
    Regex = 4,

    /// <summary>The index cannot narrow this down, so every text is looked at.</summary>
    Fuzzy = 8,

    Pinyin = 32,
}
