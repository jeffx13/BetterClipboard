using System.Text;
using System.Text.RegularExpressions;

namespace BetterClipboard.Windows.Integrations;

/// <summary>
/// A folder of ShareX with the pattern of the folders inside it, by default the month. Without the pattern every picture any
/// program saves below it would count as a screenshot.
/// </summary>
public sealed record ShareXFolderRule
{
    /// <summary>The longest first, so that "%mon2" is not read as "%mo". "%n" is missing because ShareX does not use it in paths.</summary>
    private static readonly (string Token, string Regex)[] Tokens =
    [
        ("radjective", FreeText), ("ranimal", FreeText), ("remoji", FreeText), ("height", FreeText), ("width", FreeText),
        ("unix", @"\d+"), ("guid", FreeText), ("GUID", FreeText), ("mon2", FreeText), ("mon", FreeText),
        ("iAa", FreeText), ("iaA", FreeText), ("rna", FreeText), ("uln", FreeText),
        ("yy", @"\d{2}"), ("mo", @"\d{2}"), ("w2", FreeText), ("wy", @"\d{1,2}"), ("ms", @"\d{3}"), ("mi", @"\d{2}"),
        ("pm", "(?:AM|PM)"), ("pn", FreeText), ("ia", FreeText), ("iA", FreeText), ("ib", FreeText), ("iB", FreeText),
        ("ix", FreeText), ("iX", FreeText), ("rn", FreeText), ("ra", FreeText), ("rx", FreeText), ("rX", FreeText),
        ("rf", FreeText), ("un", FreeText), ("cn", FreeText),
        ("y", @"\d{4}"), ("d", @"\d{2}"), ("h", @"\d{1,2}"), ("s", @"\d{2}"), ("t", FreeText), ("w", FreeText), ("i", FreeText),
    ];

    private const string FreeText = @"[^\\]*";

    private readonly Regex matcher;

    /// <param name="relativePattern">Empty for files directly in the folder.</param>
    public ShareXFolderRule(string root, string relativePattern)
    {
        if (!Path.IsPathFullyQualified(root))
        {
            throw new ArgumentException("The root of a ShareX folder rule must be an absolute path.", nameof(root));
        }

        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        RelativePattern = relativePattern.Replace('/', '\\').Trim('\\');

        // NonBacktracking: patterns come from a user-editable file, so no input may make matching slow.
        matcher = new Regex(ToRegex(RelativePattern), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    }

    public string Root { get; }

    private string RelativePattern { get; }

    public bool Contains(string filePath)
    {
        if (string.IsNullOrEmpty(filePath) || !Path.IsPathFullyQualified(filePath))
        {
            return false;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (directory is null)
        {
            return false;
        }

        directory = Path.TrimEndingDirectorySeparator(directory);
        if (string.Equals(directory, Root, StringComparison.OrdinalIgnoreCase))
        {
            return matcher.IsMatch(string.Empty);
        }

        return directory.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            && matcher.IsMatch(directory[(Root.Length + 1)..]);
    }

    public bool Equals(ShareXFolderRule? other) =>
        other is not null
        && string.Equals(Root, other.Root, StringComparison.OrdinalIgnoreCase)
        && string.Equals(RelativePattern, other.RelativePattern, StringComparison.Ordinal);

    public override int GetHashCode() => HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(Root), StringComparer.Ordinal.GetHashCode(RelativePattern));

    public static IReadOnlyList<string> MinimalRoots(IEnumerable<ShareXFolderRule> rules)
    {
        var roots = rules.Select(rule => rule.Root).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return roots
            .Where(root => !roots.Any(other => !string.Equals(other, root, StringComparison.OrdinalIgnoreCase)
                && root.StartsWith(other + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
    }

    internal static string ToRegex(string relativePattern)
    {
        var regex = new StringBuilder("^");
        int i = 0;
        while (i < relativePattern.Length)
        {
            if (relativePattern[i] == '%' && MatchToken(relativePattern, i + 1) is { } token)
            {
                regex.Append(token.Regex);
                i += 1 + token.Token.Length;

                // "{10}", "{3,2}", "{C:\words.txt}": ShareX reads these as the token's argument, not as text.
                if (i < relativePattern.Length && relativePattern[i] == '{')
                {
                    int close = relativePattern.IndexOf('}', i);
                    if (close > i)
                    {
                        i = close + 1;
                    }
                }

                continue;
            }

            regex.Append(Regex.Escape(relativePattern[i].ToString()));
            i++;
        }

        return regex.Append('$').ToString();
    }

    /// <summary>A "%" that begins none of them is part of the name; ending the folder there would watch the whole drive.</summary>
    /// <returns>-1 when there is none.</returns>
    internal static int FirstTokenIndex(string pattern)
    {
        for (int i = pattern.IndexOf('%', StringComparison.Ordinal); i >= 0; i = pattern.IndexOf('%', i + 1))
        {
            if (MatchToken(pattern, i + 1) is not null)
            {
                return i;
            }
        }

        return -1;
    }

    /// <returns>Null when the "%" is part of the name.</returns>
    private static (string Token, string Regex)? MatchToken(string pattern, int start)
    {
        foreach (var candidate in Tokens)
        {
            if (string.CompareOrdinal(pattern, start, candidate.Token, 0, candidate.Token.Length) == 0
                && start + candidate.Token.Length <= pattern.Length)
            {
                return candidate;
            }
        }

        return null;
    }
}
