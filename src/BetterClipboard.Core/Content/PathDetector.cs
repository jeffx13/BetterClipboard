using System.Collections.Frozen;
using System.Globalization;
using System.Text.RegularExpressions;

namespace BetterClipboard.Core.Content;

/// <summary>
/// Finds texts that are nothing but paths. When in doubt it is no path: a wrong yes puts a sentence among the files, a wrong no
/// leaves a path among the texts.
/// </summary>
public static partial class PathDetector
{
    /// <summary>Texts this long are never paths, so a cut copy of one gets the same answer.</summary>
    public const int MaxTextLength = ContentClassifier.SearchMaxChars / 2;

    private const int MaxPathLength = 32_767;

    private const int MaxSegmentLength = 255;

    private static readonly char[] Separators = ['\\', '/'];

    /// <summary>Verbs that hardly ever are in names; ordinary words like "have" are not here, so that "nice to have" can be one.</summary>
    private static readonly FrozenSet<string> ClauseWords = new[]
    {
        "is", "are", "was", "were", "has", "does", "will", "would", "should", "could", "must",
        "isn't", "aren't", "wasn't", "weren't", "hasn't", "doesn't", "don't", "didn't", "can't", "cannot",
        "won't", "wouldn't", "shouldn't", "couldn't",
        "contains", "includes", "stores", "shows", "means", "refers", "exists",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>Words that titles keep in lower case, like "Call of Duty"; never the last one.</summary>
    private static readonly FrozenSet<string> TitleConnectors = new[]
    {
        "of", "the", "and", "a", "an", "for", "in", "on", "at", "to", "by", "with", "from",
        "de", "la", "le", "les", "el", "du", "des", "del", "da", "di", "van", "von", "der", "den", "und", "et", "y",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> BareFileNames = new[]
    {
        "Makefile", "makefile", "GNUmakefile", "Dockerfile", "Containerfile", "Jenkinsfile", "Vagrantfile",
        "Procfile", "Gemfile", "Rakefile", "Brewfile", "Podfile", "Justfile", "justfile", "Snakefile", "Caddyfile",
        "LICENSE", "LICENCE", "COPYING", "README", "CHANGELOG", "AUTHORS", "CONTRIBUTORS", "CODEOWNERS", "NOTICE",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>As written: src/node.js is still a path.</summary>
    private static readonly FrozenSet<string> TechnologyNames = new[]
    {
        "Node.js", "Next.js", "Nuxt.js", "Vue.js", "React.js", "Express.js", "Nest.js", "Ember.js", "Backbone.js",
        "Angular.js", "Three.js", "D3.js", "Chart.js", "Alpine.js", "Solid.js", "Svelte.js", "Deno.js", "Bun.js",
        "Moment.js", "Day.js", "Pixi.js", "Phaser.js", "Knockout.js", "Meteor.js", "Koa.js", "Hapi.js", "Sails.js",
        "Mocha.js", "Electron.js", "Vite.js", "Socket.IO", "Socket.io", "Cypress.io",
        "ASP.NET", "VB.NET", "ADO.NET", "ML.NET",
    }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> LatexCommands = new[]
    {
        "alpha", "beta", "gamma", "delta", "epsilon", "varepsilon", "zeta", "eta", "theta", "vartheta", "iota",
        "kappa", "lambda", "mu", "nu", "xi", "pi", "rho", "sigma", "tau", "upsilon", "phi", "varphi", "chi", "psi",
        "omega", "Gamma", "Delta", "Theta", "Lambda", "Xi", "Pi", "Sigma", "Phi", "Psi", "Omega",
        "frac", "dfrac", "sqrt", "sum", "prod", "int", "oint", "lim", "infty", "partial", "nabla", "cdot", "cdots",
        "ldots", "times", "pm", "leq", "geq", "neq", "approx", "equiv", "left", "right", "big", "Big", "bigg",
        "mathbb", "mathcal", "mathrm", "mathbf", "textbf", "textit", "emph", "begin", "end", "item", "section",
        "subsection", "label", "ref", "cite", "hline", "newline", "quad", "qquad", "hspace", "vspace", "forall",
        "exists", "subset", "cup", "cap", "rightarrow", "leftarrow", "Rightarrow", "Leftarrow", "overline", "hat",
        "vec", "tilde",
    }.ToFrozenSet(StringComparer.Ordinal);

    private enum Anchor
    {
        Drive,

        Unc,

        Device,

        Home,

        Dot,

        Variable,

        Root,

        BackslashRoot,

        None,
    }

    /// <returns>Empty when the text is anything else.</returns>
    public static IReadOnlyList<string> GetPaths(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxTextLength)
        {
            return [];
        }

        var paths = new List<string>();
        foreach (var rawLine in text.AsSpan().EnumerateLines())
        {
            var line = rawLine.Trim();
            if (!line.IsEmpty && !TryReadLine(line.ToString(), paths))
            {
                // One line that is not paths makes the text prose that happens to mention paths.
                return [];
            }
        }

        return paths;
    }

    public static int CountPaths(string? text) => GetPaths(text).Count;

    private static bool TryReadLine(string line, List<string> paths)
    {
        // One path a line, spaces included. A space never separates two paths: that is a command with its arguments.
        if (TryReadPath(line, out var single))
        {
            paths.Add(single);
            return true;
        }

        // A tab does: cells of a row copied from a table or a spreadsheet.
        var cells = line.Split('\t', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return cells.Length > 1 && TryReadAll(cells, paths);
    }

    private static bool TryReadAll(IReadOnlyList<string> pieces, List<string> paths)
    {
        var found = new string[pieces.Count];
        for (int i = 0; i < pieces.Count; i++)
        {
            if (!TryReadPath(pieces[i], out found[i]))
            {
                return false;
            }
        }

        paths.AddRange(found);
        return true;
    }

    private static bool TryReadPath(string piece, out string path)
    {
        path = string.Empty;
        if (!TryUnquote(piece, out var candidate, out bool quoted) || candidate.Length > MaxPathLength || !IsPath(candidate, quoted))
        {
            return false;
        }

        path = candidate;
        return true;
    }

    private static bool TryUnquote(string piece, out string inner, out bool quoted)
    {
        inner = piece;
        quoted = false;
        if (ClosingQuote(piece[0]) is not char close)
        {
            return true;
        }

        // An opening quote needs its partner at the very end; otherwise it is a quoted word inside prose.
        if (piece.Length < 3 || piece[^1] != close)
        {
            return false;
        }

        inner = piece[1..^1].Trim();
        quoted = true;

        // The delimiters inside again would mean nested or adjacent quoted strings ("'a' 'b'"), not one path.
        return inner.Length > 0 && inner.IndexOf(piece[0]) < 0 && inner.IndexOf(close) < 0;
    }

    private static char? ClosingQuote(char c) => c switch
    {
        '"' => '"',
        '\'' => '\'',
        '`' => '`',
        '\u201C' => '\u201D', // “ … ”
        '\u2018' => '\u2019', // ‘ … ’
        _ => null,
    };

    private static bool IsPath(string p, bool quoted)
    {
        // "\\?\" holds the one '?' a path may contain, so the character check starts after the device prefix.
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal))
        {
            return HasOnlyPathCharacters(p[4..]) && CheckSegments(p[4..], Anchor.Device, quoted);
        }

        if (!HasOnlyPathCharacters(p))
        {
            return false;
        }

        if (p.StartsWith("file:/", StringComparison.OrdinalIgnoreCase))
        {
            return IsFileUri(p);
        }

        if (p.StartsWith(@"\\", StringComparison.Ordinal))
        {
            return IsUncPath(p[2..], quoted);
        }

        if (p.Length >= 3 && char.IsAsciiLetter(p[0]) && p[1] == ':' && IsSeparator(p[2]))
        {
            return CheckSegments(p[3..], Anchor.Drive, quoted);
        }

        if (p.Length >= 2 && p[0] == '~' && IsSeparator(p[1]))
        {
            return CheckSegments(p[2..], Anchor.Home, quoted);
        }

        if (p.Length >= 2 && p[0] == '.' && IsSeparator(p[1]))
        {
            return CheckSegments(p[2..], Anchor.Dot, quoted);
        }

        if (p.Length >= 3 && p[0] == '.' && p[1] == '.' && IsSeparator(p[2]))
        {
            return CheckSegments(p[3..], Anchor.Dot, quoted);
        }

        if (VariablePrefix().Match(p) is { Success: true } variable)
        {
            return CheckSegments(p[variable.Length..], Anchor.Variable, quoted);
        }

        return p[0] switch
        {
            '/' => CheckSegments(p[1..], Anchor.Root, quoted),
            '\\' => CheckSegments(p[1..], Anchor.BackslashRoot, quoted),
            _ => CheckSegments(p, Anchor.None, quoted),
        };
    }

    private static bool HasOnlyPathCharacters(string p)
    {
        for (int i = 0; i < p.Length; i++)
        {
            char c = p[i];
            if (char.IsHighSurrogate(c) && i + 1 < p.Length && char.IsLowSurrogate(p[i + 1]))
            {
                // An emoji or a supplementary-plane letter: legal in names.
                i++;
                continue;
            }

            if (c is '<' or '>' or '"' or '|' or '?' or '*' or '`' or '\u201C' or '\u201D')
            {
                return false;
            }

            switch (char.GetUnicodeCategory(c))
            {
                // Nobody means to copy these in a path.
                case UnicodeCategory.Control:
                case UnicodeCategory.Format:
                case UnicodeCategory.LineSeparator:
                case UnicodeCategory.ParagraphSeparator:
                case UnicodeCategory.Surrogate:
                    return false;

                // No-break, thin and ideographic spaces come from formatted documents, not from file names.
                case UnicodeCategory.SpaceSeparator when c != ' ':
                    return false;
            }
        }

        return true;
    }

    private static bool IsFileUri(string p)
    {
        // A URI writes a space as %20: whitespace means words follow the URI.
        if (p.Any(char.IsWhiteSpace))
        {
            return false;
        }

        return Uri.TryCreate(p, UriKind.Absolute, out var uri) && uri.IsFile && uri.AbsolutePath.Length > 1;
    }

    private static bool IsUncPath(string rest, bool quoted)
    {
        // "\\server" alone is rare, and a server of one letter is how an escaped "\n" or "\t" begins in source code.
        int separator = rest.IndexOfAny(Separators);
        if (separator < 2 || separator > MaxSegmentLength)
        {
            return false;
        }

        for (int i = 0; i < separator; i++)
        {
            char c = rest[i];
            if (!char.IsLetterOrDigit(c) && c is not ('.' or '-' or '_' or '$' or '@'))
            {
                return false;
            }
        }

        return CheckSegments(rest[(separator + 1)..], Anchor.Unc, quoted);
    }

    private static bool CheckSegments(string rest, Anchor anchor, bool quoted)
    {
        // "C:\\Users\\me" is a path escaped in JSON or C#; without such a clear start, a doubled separator means a URL, a comment
        // or an escape.
        bool strong = anchor is not (Anchor.Root or Anchor.BackslashRoot or Anchor.None);
        var parts = rest.Split(Separators);
        bool trailing = parts.Length > 1 && parts[^1].Length == 0;
        var segments = new List<string>(parts.Length);
        for (int i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length > 0)
            {
                segments.Add(parts[i]);
            }
            else if (i < parts.Length - 1 && !strong)
            {
                return false;
            }
        }

        for (int i = 0; i < segments.Count; i++)
        {
            // The first part of "/a/b" ends where a command's arguments begin ("/load-file docs/a.md"), and that of a plain
            // relative path where a command's name ends ("python scripts/build.py").
            bool spacesAllowed = anchor switch
            {
                Anchor.Root => i > 0,
                Anchor.None => quoted,
                _ => quoted || strong,
            };
            if (!IsValidSegment(segments[i], spacesAllowed, driveAllowed: anchor == Anchor.Device && i == 0))
            {
                return false;
            }

            bool wordsAsQuoted = quoted && !(anchor == Anchor.None && i == 0);
            if (segments[i].Contains(' ') && !AreWordsPlausible(segments[i], wordsAsQuoted))
            {
                return false;
            }
        }

        return anchor switch
        {
            // "C:\" and "%TEMP%\" are folders themselves.
            Anchor.Drive or Anchor.Variable => true,
            Anchor.Unc or Anchor.Device or Anchor.Home or Anchor.Dot => segments.Count > 0,
            Anchor.Root => HasRootEvidence(segments, trailing),
            Anchor.BackslashRoot => HasBackslashRootEvidence(segments, trailing),
            _ => HasRelativeEvidence(segments, trailing),
        };
    }

    private static bool IsValidSegment(string segment, bool spacesAllowed, bool driveAllowed)
    {
        if (segment.Length > MaxSegmentLength)
        {
            return false;
        }

        if (segment is "." or "..")
        {
            return true;
        }

        // Windows drops dots at the end, and a sentence's punctuation or an assignment's "=" is not part of a name.
        char last = segment[^1];
        if (last is '.' or ',' or ';' or '=')
        {
            return false;
        }

        // ':' is a drive or a stream ("file.txt:Zone.Identifier", "user@host:dir"), never part of a name.
        int colon = segment.IndexOf(':');
        if (colon >= 0 && !(driveAllowed && segment.Length == 2 && colon == 1 && char.IsAsciiLetter(segment[0])))
        {
            return false;
        }

        // Prose puts spaces beside separators, names do not.
        return !segment.Contains(' ')
            || (spacesAllowed && segment[0] != ' ' && last != ' ' && !segment.Contains("  ", StringComparison.Ordinal));
    }

    private static bool AreWordsPlausible(string segment, bool quoted)
    {
        var words = segment.Split(' ');
        for (int i = 0; i < words.Length; i++)
        {
            var word = words[i];

            // An option, or words after a complete file name, mean a command or a sentence: "./lint.sh src/a.sh", "file.txt is
            // here".
            if (IsOption(word)
                || (i < words.Length - 1 && (HasExtension(word) || IsDotFile(word)))
                || (i > 0 && ClauseWords.Contains(word)))
            {
                return false;
            }
        }

        if (quoted || NewFolder().IsMatch(segment))
        {
            return true;
        }

        // Lowercase words after the first tell a sentence ("temp is here") from a name ("Program Files").
        for (int i = 1; i < words.Length; i++)
        {
            if (!IsNameWord(words[i]) && !TitleConnectors.Contains(words[i]))
            {
                return false;
            }
        }

        // A connector or a lone symbol at the end belongs to a cut-off phrase ("C:\Games\Call of", "C:\Tools -").
        var lastWord = words[^1];
        return !TitleConnectors.Contains(lastWord) && !(lastWord.Length == 1 && !char.IsLetterOrDigit(lastWord[0]));
    }

    private static bool IsOption(string word) =>
        word.Length >= 2 && word[0] == '-'
        && (char.IsLetter(word[1]) || (word[1] == '-' && word.Length > 2 && char.IsLetter(word[2])));

    private static bool IsNameWord(string word)
    {
        if (word[0] is '(' or '[' or '{')
        {
            var inside = word.AsSpan(1).TrimEnd(")]}");
            return inside.IsEmpty || char.IsUpper(inside[0]) || inside.IndexOfAnyInRange('0', '9') >= 0;
        }

        char first = word[0];
        return char.IsUpper(first) || char.IsDigit(first) || !char.IsLetter(first)
            || word.Any(char.IsUpper)
            || VersionWord().IsMatch(word);
    }

    private static bool HasRootEvidence(List<string> segments, bool trailing)
    {
        // One segment is a slash command or a switch ("/help", "/s"); digits only are dates or fractions.
        if (segments.Count < 2 || segments.TrueForAll(IsDigitsOnly))
        {
            return false;
        }

        if (segments.Count == 2)
        {
            string first = segments[0], last = segments[1];

            // "/r/programming", "/u/name": a single-letter root needs a file name ("/c/notes.txt" in Git Bash).
            if (first.Length == 1 && char.IsAsciiLetter(first[0]) && (trailing || !HasFileName(last)))
            {
                return false;
            }

            // "/abc/gi": a JavaScript regular expression with its flags.
            if (!trailing && RegexFlags().IsMatch(last))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasBackslashRootEvidence(List<string> segments, bool trailing)
    {
        if (segments.Count < 2)
        {
            return false;
        }

        foreach (var segment in segments)
        {
            // Single letters are regex classes and escapes ("\d\w", "\n\t"); LaTeX chains its commands.
            if (segment.Length < 2 || LatexCommands.Contains(segment))
            {
                return false;
            }
        }

        if (segments.TrueForAll(segment => EscapeSequence().IsMatch(segment)))
        {
            return false;
        }

        return segments.Count >= 3 || (!trailing && HasFileName(segments[^1]));
    }

    private static bool HasRelativeEvidence(List<string> segments, bool trailing)
    {
        // Only a file name at the end tells folder/file.cs from "and/or", "24/7", "TCP/IP" or "src/".
        if (segments.Count < 2 || trailing || !HasFileName(segments[^1]))
        {
            return false;
        }

        // A web address without its scheme, or an assignment or option in front of the path.
        var first = segments[0];
        if (LooksLikeHost(first) || first.Contains('=') || first[0] == '-')
        {
            return false;
        }

        foreach (var segment in segments)
        {
            // "Ph.D/M.Sc", "B.A/M.A": degrees and abbreviations have the dots of file names.
            if (Abbreviation().IsMatch(segment))
            {
                return false;
            }
        }

        // Two file names around a slash divide one thing by another ("self.x/self.y").
        return !(segments.Count == 2 && (HasExtension(segments[0]) || IsTechnologyPair(segments[0], segments[1])));
    }

    private static bool HasFileName(string name) => HasExtension(name) || IsDotFile(name) || BareFileNames.Contains(name);

    private static bool HasExtension(string name)
    {
        int dot = name.LastIndexOf('.');
        if (dot <= 0 || dot == name.Length - 1 || name.Length - dot - 1 > 16 || !char.IsAsciiLetterOrDigit(name[dot + 1]))
        {
            return false;
        }

        bool lower = false, upper = false;
        foreach (char c in name.AsSpan(dot + 1))
        {
            if (char.IsAsciiLetterLower(c))
            {
                lower = true;
            }
            else if (char.IsAsciiLetterUpper(c))
            {
                upper = true;
            }
            else if (!char.IsAsciiDigit(c) && c is not ('_' or '-'))
            {
                return false;
            }
        }

        // Extensions are written in one case (.txt, .JPG); "Count", "Length" and "toString" are members of code.
        return lower != upper;
    }

    /// <summary>.gitignore, .env; not .NET: technologies are written in capitals.</summary>
    private static bool IsDotFile(string name)
    {
        if (name.Length < 3 || name[0] != '.' || name[1] == '.')
        {
            return false;
        }

        bool lower = false;
        foreach (char c in name.AsSpan(1))
        {
            if (char.IsAsciiLetterLower(c))
            {
                lower = true;
            }
            else if (!char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-'))
            {
                return false;
            }
        }

        return lower;
    }

    private static bool IsDigitsOnly(string segment) => segment.All(char.IsAsciiDigit);

    private static bool LooksLikeHost(string segment) =>
        segment == "localhost" || IPv4Address().IsMatch(segment) || HostName().IsMatch(segment);

    private static bool IsTechnologyPair(string first, string last) =>
        TechnologyNames.Contains(last) && (TechnologyNames.Contains(first) || first.Any(char.IsUpper));

    private static bool IsSeparator(char c) => c is '\\' or '/';

    [GeneratedRegex(@"^(?:%[A-Za-z_][A-Za-z0-9_.()-]*%|\$(?i:env):[A-Za-z_][A-Za-z0-9_]*|\$\{(?:(?i:env):)?[A-Za-z_][A-Za-z0-9_.()-]*\})[\\/]", RegexOptions.CultureInvariant)]
    private static partial Regex VariablePrefix();

    [GeneratedRegex("^[dgimsuvy]{1,4}$", RegexOptions.CultureInvariant)]
    private static partial Regex RegexFlags();

    [GeneratedRegex("^(?:x[0-9A-Fa-f]{2,4}|u[0-9A-Fa-f]{4}|U[0-9A-Fa-f]{8}|[0-7]{2,3})$", RegexOptions.CultureInvariant)]
    private static partial Regex EscapeSequence();

    [GeneratedRegex(@"^(?:\p{Lu}\p{Ll}{0,2}\.)+\p{Lu}\p{Ll}{0,2}$", RegexOptions.CultureInvariant)]
    private static partial Regex Abbreviation();

    [GeneratedRegex("^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\\.)+(?:com|net|org|io|dev|app|ai|co|info|biz|edu|gov|uk|de|fr|il|ru|cn|jp|br|nl|eu|us|ca|au|xyz|me|tv|ly|gg|site|online|cloud|tech)$", RegexOptions.CultureInvariant)]
    private static partial Regex HostName();

    [GeneratedRegex("^[0-9]{1,3}(?:\\.[0-9]{1,3}){3}$", RegexOptions.CultureInvariant)]
    private static partial Regex IPv4Address();

    [GeneratedRegex("^New folder(?: \\([0-9]+\\))?$", RegexOptions.CultureInvariant)]
    private static partial Regex NewFolder();

    [GeneratedRegex("^v[0-9][0-9.]*$", RegexOptions.CultureInvariant)]
    private static partial Regex VersionWord();
}
