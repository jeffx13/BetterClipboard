using System.Text;

namespace BetterClipboard.Core.NotepadPlusPlus;

/// <summary>The files Notepad++ was started with: opened by the user even when its last session had them too.</summary>
public static class NotepadPlusPlusCommandLine
{
    public static IReadOnlyList<string> FilesToOpen(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return [];
        }

        var parameters = Split(SkipProgramName(commandLine));
        StripIgnored(parameters);
        bool notepadStyle = parameters.RemoveAll(p => p == "-notepadStyleCmdline") > 0;
        if (notepadStyle && parameters.Exists(p => p is "/p" or "/P"))
        {
            // Notepad's print switch: Notepad++ prints and quits; nothing is opened for the user.
            return [];
        }

        if (parameters.Exists(p => p is "-openSession" or "-quickPrint" or "-export=functionList"))
        {
            return [];
        }

        var files = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in parameters)
        {
            var candidate = parameter.Trim();
            if (candidate.Length == 0 || candidate[0] == '-' || !Path.IsPathFullyQualified(candidate))
            {
                continue;
            }

            if (seen.Add(candidate))
            {
                files.Add(candidate);
            }
        }

        return files;
    }

    private static string SkipProgramName(string commandLine)
    {
        var line = commandLine.TrimStart();
        int end;
        if (line.StartsWith('"'))
        {
            end = line.IndexOf('"', 1);
            end = end < 0 ? line.Length : end + 1;
        }
        else
        {
            end = line.IndexOfAny([' ', '\t']);
            end = end < 0 ? line.Length : end;
        }

        return line[end..].TrimStart();
    }

    private static List<string> Split(string arguments)
    {
        var parameters = new List<string>();
        var current = new StringBuilder();
        bool inToken = false, inFileQuotes = false, inValueQuotes = false;
        int zArgument = 0;
        for (int i = 0; i < arguments.Length; i++)
        {
            char ch = arguments[i];
            if (ch == '"')
            {
                if (!inValueQuotes && !inFileQuotes && i > 0 && arguments[i - 1] == '=')
                {
                    // An option's quoted value: the quotes stay part of the argument.
                    inValueQuotes = true;
                    current.Append(ch);
                }
                else if (inValueQuotes)
                {
                    inValueQuotes = false;
                    current.Append(ch);
                }
                else if (!inFileQuotes)
                {
                    // A quoted file name starts a new argument (Notepad++ ends the previous one here).
                    Flush(parameters, current, ref inToken);
                    inFileQuotes = true;
                    inToken = true;
                    if (zArgument == 1)
                    {
                        zArgument = 2;
                    }
                }
                else
                {
                    inFileQuotes = false;
                    Flush(parameters, current, ref inToken);
                }

                continue;
            }

            if ((ch == ' ' || ch == '\t') && !inFileQuotes && !inValueQuotes)
            {
                Flush(parameters, current, ref inToken);
                if (parameters.Count > 0 && parameters[^1] == "-z" && zArgument == 0)
                {
                    zArgument = 1;
                }

                continue;
            }

            if (!inToken)
            {
                inToken = true;
                if (zArgument == 2)
                {
                    // After "-z X", the rest of the line is one argument, spaces and all (an unquoted Notepad-style path).
                    current.Append(arguments.AsSpan(i));
                    Flush(parameters, current, ref inToken);
                    return parameters;
                }
            }

            current.Append(ch);
        }

        Flush(parameters, current, ref inToken);
        return parameters;
    }

    private static void Flush(List<string> parameters, StringBuilder current, ref bool inToken)
    {
        if (inToken)
        {
            parameters.Add(current.ToString());
        }

        current.Clear();
        inToken = false;
    }

    private static void StripIgnored(List<string> parameters)
    {
        for (int i = 0; i < parameters.Count;)
        {
            if (parameters[i] == "-z")
            {
                parameters.RemoveRange(i, Math.Min(2, parameters.Count - i));
            }
            else
            {
                i++;
            }
        }
    }
}
