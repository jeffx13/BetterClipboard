using System.Globalization;

namespace BetterClipboard.Core.Cli;

public sealed record CliInvocation
{
    public CliRequest? Request { get; init; }

    public bool Json { get; init; }

    public string? OutputFile { get; init; }

    public bool ReadStdin { get; init; }

    public bool PasswordFromStdin { get; init; }

    public bool ShowHelp { get; init; }

    public string? HelpTopic { get; init; }

    public bool ShowVersion { get; init; }

    public string? Error { get; init; }
}

/// <summary>The grammar of bclip. Items are named by id or <c>--recent N</c>, never "#1": "#" starts a comment in bash and PowerShell.</summary>
public static class CliArguments
{
    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["list"] = CliCommands.List, ["ls"] = CliCommands.List, ["history"] = CliCommands.List,
        ["search"] = CliCommands.Search, ["find"] = CliCommands.Search,
        ["grep"] = CliCommands.Grep,
        ["get"] = CliCommands.Get, ["show"] = CliCommands.Get, ["cat"] = CliCommands.Get,
        ["copy"] = CliCommands.Copy, ["cp"] = CliCommands.Copy, ["pick"] = CliCommands.Copy,
        ["put"] = CliCommands.Put, ["set"] = CliCommands.Put,
        ["pin"] = CliCommands.Pin, ["unpin"] = CliCommands.Unpin,
        ["delete"] = CliCommands.Delete, ["rm"] = CliCommands.Delete, ["del"] = CliCommands.Delete,
        ["forget"] = CliCommands.Forget,
        ["title"] = CliCommands.Title, ["name"] = CliCommands.Title,
        ["groups"] = CliCommands.Groups,
        ["group"] = CliCommands.Group, ["ungroup"] = CliCommands.Ungroup,
        ["wait"] = CliCommands.Wait, ["watch"] = CliCommands.Wait,
        ["status"] = CliCommands.Status, ["stats"] = CliCommands.Status,
        ["prompts"] = CliCommands.Prompts,
        ["prompt"] = CliCommands.Prompt,
        ["export"] = CliCommands.Export,
        ["import"] = CliCommands.Import,
    };

    /// <summary>
    /// What each command knows, besides --json. Any other option is refused: "delete -r 1 -f links" would delete something else
    /// than meant.
    /// </summary>
    private static readonly Dictionary<string, string[]> Options = new(StringComparer.Ordinal)
    {
        [CliCommands.List] = ["--limit", "--offset", "--sort", "--filter", "--group", "--since", "--full", "--out"],
        [CliCommands.Search] = ["--limit", "--offset", "--sort", "--filter", "--group", "--since", "--full", "--out"],
        [CliCommands.Grep] = ["--ignore-case", "--limit", "--offset", "--filter", "--group", "--since", "--full", "--out"],
        [CliCommands.Get] = ["--recent", "--format", "--out"],
        [CliCommands.Copy] = ["--recent", "--plain"],
        [CliCommands.Put] = [],
        [CliCommands.Pin] = ["--recent"],
        [CliCommands.Unpin] = ["--recent"],
        [CliCommands.Delete] = ["--recent"],
        [CliCommands.Forget] = ["--recent"],
        [CliCommands.Title] = ["--recent", "--remove"],
        [CliCommands.Groups] = ["--out"],
        [CliCommands.Group] = ["--recent"],
        [CliCommands.Ungroup] = ["--recent"],
        [CliCommands.Wait] = ["--timeout", "--out"],
        [CliCommands.Status] = ["--out"],
        [CliCommands.Prompts] = ["--agent", "--limit", "--offset", "--since", "--all", "--full", "--out"],
        [CliCommands.Prompt] = ["--out"],
        [CliCommands.Export] = ["--password-stdin"],
        [CliCommands.Import] = ["--password-stdin"],
    };

    private static readonly HashSet<string> Switches = ["--ignore-case", "--full", "--plain", "--all", "--remove", "--password-stdin", "--json"];

    public static CliInvocation Parse(IReadOnlyList<string> args, DateTimeOffset now) =>
        // Looked up on its own, because a mistake before it is answered as JSON, too.
        ParseCommand(args, now) with { Json = args.TakeWhile(arg => arg != "--").Contains("--json") };

    private static CliInvocation ParseCommand(IReadOnlyList<string> args, DateTimeOffset now)
    {
        if (args.Count == 0)
        {
            return new CliInvocation { ShowHelp = true };
        }

        var first = args[0];
        if (first is "-h" or "--help" or "help" or "/?")
        {
            return new CliInvocation { ShowHelp = true, HelpTopic = args.Count > 1 && Aliases.TryGetValue(args[1], out var topic) ? topic : null };
        }

        if (first is "--version" or "version")
        {
            return new CliInvocation { ShowVersion = true };
        }

        if (!Aliases.TryGetValue(first, out var command))
        {
            return Fail($"Unknown command '{first}'. Run 'bclip help' for the list of commands.");
        }

        var positional = new List<string>();
        var options = new Dictionary<string, string?>(StringComparer.Ordinal);
        bool optionsEnded = false;
        for (int i = 1; i < args.Count; i++)
        {
            var arg = args[i];
            if (optionsEnded || arg == "-" || !arg.StartsWith('-') || IsNegativeNumber(arg))
            {
                positional.Add(arg);
                continue;
            }

            if (arg == "--")
            {
                optionsEnded = true;
                continue;
            }

            string name = arg;
            string? value = null;
            int equals = arg.IndexOf('=');
            if (arg.StartsWith("--", StringComparison.Ordinal) && equals > 2)
            {
                name = arg[..equals];
                value = arg[(equals + 1)..];
            }

            if (name is "-h" or "--help")
            {
                return new CliInvocation { ShowHelp = true, HelpTopic = command };
            }

            if (name is "--password" or "-p")
            {
                return Fail("A password is never taken from an argument (it would stay in your shell's history and in the process list). Use --password-stdin, or type it at the prompt.");
            }

            string option = Canonical(name);
            if (option != "--json" && !Options[command].Contains(option))
            {
                return Fail($"{command} has no option {name}, only {string.Join(", ", Options[command].Append("--json"))} (see: bclip help {command})."
                    + (command is CliCommands.Search or CliCommands.Grep or CliCommands.Put or CliCommands.Title or CliCommands.Prompts ? " Put -- before a text that begins with '-'." : string.Empty));
            }

            if (Switches.Contains(option) && value is not null)
            {
                return Fail($"Option {name} takes no value.");
            }

            if (!Switches.Contains(option) && value is null)
            {
                if (i + 1 >= args.Count)
                {
                    return Fail($"Option {name} needs a value.");
                }

                value = args[++i];
            }

            options[option] = value;
        }

        return Build(command, positional, options, now);
    }

    public static string Help(string? topic) => HelpBody(topic) + "\n";

    private static string HelpBody(string? topic) => topic switch
    {
        CliCommands.List => $$"""
            bclip list [-n N] [--offset N] [-f FILTER] [-g GROUP] [-s SINCE] [--sort recent|size] [--full] [-o FILE] [--json]
              Recent items, newest first: id (* = pinned, + = in a group), kind, age, source app, [title] first line.
              A last line on standard error says how many there are and how to get the next ones; in JSON that is
              "total" and "more".
              -g shows only what is in that group (bclip groups lists them). JSON "groupNames": an item's groups.
              --sort size lists the largest items first, with their sizes: where to start when the history size
              budget fills up (bclip status shows how full it is). Pinned items (*) and items in groups (+; JSON
              "groups": N) do not count toward the budget, so deleting them frees no room in it.
              FILTER: {{CliCommandProcessor.FilterNames}}.
              --full adds each item's whole text.
              files = copied files plus text that is nothing but paths (kind "path"; JSON: "paths": N).
              run = commands run with Win+R, kept beyond Windows' 26 (JSON: "lastRun").
              snipping = screenshots Snipping Tool or Win+PrtScn saved (origin "screenshot"), and everything
              Snipping Tool copied.
              A picture whose file is known (a screenshot ShareX, Snipping Tool or Win+PrtScn saved) has JSON
              "file": its path, name, extension, format, sizeBytes, created and modified, as they were when read.
              notepad++ (also npp) = the text of Notepad++'s unsaved tabs (origin "notepad++-tab", JSON
              "sourceTitle": the tab), files opened in Notepad++ (origin "notepad++-file"), and copies made in it.
              everything = what was copied from voidtools Everything, or pasted/kept from the panel's
              Everything tab (origin "everything"); the files only opened in Everything stay in Everything.
              pwsh / cmd = commands pasted or kept from the panel's Pwsh / Cmd tab (origins "powershell" /
              "cmd"); the commands only in PowerShell's history file or a cmd window stay there.
              claude / codex = prompts pasted or kept from the panel's Claude / Codex tab (origins "claude" /
              "codex"); every prompt you sent is in the prompt archive instead: bclip prompts.
            """,
        CliCommands.Search => """
            bclip search <words...> [-n N] [--offset N] [-f FILTER] [-g GROUP] [-s SINCE] [--sort recent|size] [--full] [-o FILE] [--json]
              Items whose text or title contains every word (case-insensitive substring, any language).
              Exit code 1 when nothing matches. --sort size: the largest matches first.
              Says how many match and whether more follow, like bclip list.
            """,
        CliCommands.Copy => """
            bclip copy [ID | -r N] [--plain]
              Puts an item back on the clipboard with all its formats (default: the latest item),
              like picking it in the Win+V panel but without pasting. --plain copies text only.
            """,
        CliCommands.Pin or CliCommands.Unpin => """
            bclip pin [ID | -r N]    bclip unpin [ID | -r N]
              Pinned items are kept forever: retention limits and "clear history" skip them.
            """,
        CliCommands.Delete => """
            bclip delete <ID... | -r N>
              Deletes items for good (a later import from Windows' history does not bring them back).
              Several ids are deleted together: bclip delete 812 640 77. Pinned items and items in groups go too when named; the size budget does
              not count them, so deleting them frees disk space but not room in the budget.
            """,
        CliCommands.Forget => """
            bclip forget <ID | -r N>
              Forget forever: deletes the item and never records its content again, from any app.
              Line endings and surrounding spaces don't matter; everything else must match.
              Undo it in Settings › Privacy › Forgotten forever (bclip cannot allow it again).
            """,
        CliCommands.Title => """
            bclip title <ID | -r N> <WORDS...>    bclip title <ID | -r N> --remove
              Gives an item a title, or takes it away. Titles show in lists as [title]; search and grep find them.
            """,
        CliCommands.Groups => """
            bclip groups [-o FILE] [--json]
              Your groups: id, number of items, name. bclip list -g NAME shows what is in one.
            """,
        CliCommands.Group or CliCommands.Ungroup => """
            bclip group <NAME> <ID... | -r N>    bclip ungroup <NAME> <ID... | -r N>
              Puts items into a group, or takes them out: bclip group "To read" 812 640.
              NAME is a group's name (upper or lower case) or its id, see bclip groups. Items in a group are kept
              like pinned ones; an item can be in several. New groups are made in the panel.
            """,
        CliCommands.Status => """
            bclip status [-o FILE] [--json]
              Version, item count and size, whether capture is paused, and listener statistics.
              Also the history's limits and how full they are (JSON "budget"): the size budget used, in per cent
              (once it is full the oldest pictures and files are removed first, then the oldest text), how long items
              are kept, the largest item, and the history file's size on disk. Pinned items and items in groups are
              not counted.
              To free space: bclip list --sort size, then bclip delete the ids you no longer need.
            """,
        CliCommands.Prompts => """
            bclip prompts [WORDS...] [-a claude|codex] [-n N] [--offset N] [-s SINCE] [--all] [--full] [-o FILE] [--json]
              Prompts you sent to Claude Code and Codex, newest first, from BetterClipboard's prompt archive
              (Settings › App tabs): id, agent, age, project folder, times sent, first line.
              WORDS narrow it like search (every word, case-insensitive substring); exit code 1 when nothing matches.
              One row per prompt text (with how often it was sent); --all lists every send with its own time.
              --full adds each prompt's whole text. The ids are the archive's: print one with bclip prompt ID.
              Says how many there are and whether more follow, like bclip list.
            """,
        CliCommands.Prompt => """
            bclip prompt <ID> [-o FILE] [--json]
              Prints one archived prompt's full text exactly (the id from bclip prompts).
            """,
        CliCommands.Export => """
            bclip export <FILE> [--password-stdin]
              Writes the pinned and grouped items (text, formats, pictures, titles, groups, pin order, times) into FILE, encrypted
              with a password (AES-256-GCM, key from PBKDF2-HMAC-SHA256, 600,000 rounds). The password is asked at a
              hidden prompt (twice), or read from the first line of standard input with --password-stdin
              (echo "..." | bclip export pinned.bcpin --password-stdin); it is never taken from an argument.
              Exit code 1 when nothing is pinned or in a group.
            """,
        CliCommands.Import => """
            bclip import <FILE> [--password-stdin]
              Adds the items of a file written by bclip export or by Settings › History, pinned and in their groups as they were.
              Items whose content the history holds already get what they lack of that; content forgotten forever stays out.
              A wrong password or a damaged file imports nothing. The password is asked at a
              hidden prompt or read from the first line of standard input with --password-stdin.
            """,
        CliCommands.Grep => """
            bclip grep <regex> [-i] [-n N] [--offset N] [-f FILTER] [-g GROUP] [-s SINCE] [--full] [-o FILE] [--json]
              Lines matching a .NET regular expression, printed as id:line: text, newest items first; a matching
              title as id:title: text (JSON "title": true, "line": 0).
              -n and --offset count items, not lines. Exit code 1 when nothing matches.
              A last line on standard error says whether more items match (JSON "more"). It stops looking at the
              first one that no longer fits, so JSON "total" is there only when no more follow.
              Quote the pattern; use -- before patterns that start with '-'.
            """,
        CliCommands.Get => """
            bclip get [ID | -r N] [--format F] [-o FILE] [--json]
              Prints an item's content exactly (default: the latest item).
              --format auto | text | html | rtf | files | png | formats
              Images are written as PNG and need -o FILE (then read the file).
            """,
        CliCommands.Put => """
            bclip put [TEXT | -]
              Copies TEXT (or standard input) to the clipboard and saves it in history.
            """,
        CliCommands.Wait => """
            bclip wait [-t SECONDS] [-o FILE] [--json]
              Waits until something is copied (default 60 s, max 3600) and prints it. What is pasted from the
              history meanwhile does not count.
              Exit code 1 on timeout, 3 at once while recording is paused. Handy for "copy the error and I will read it".
            """,
        _ => $$"""
            bclip — BetterClipboard's command line (turn it on in Settings › Privacy)

            Usage: bclip <command> [arguments] [options]

              list                  Recent items, newest first
              search <words...>     Items containing all words (substring, any language)
              grep <regex>          Matching lines, like grep -n (see: bclip help grep)
              get [ID]              Print an item's content (default: the latest)
              copy [ID]             Put an item back on the clipboard (default: the latest)
              put [TEXT | -]        Copy text (or stdin) to the clipboard and history
              pin [ID] | unpin [ID] Pin or unpin (default: the latest)
              delete <ID...>        Delete items (several ids at once)
              forget <ID>           Delete an item and never record its content again
              title <ID> <WORDS...> Give an item a title (--remove takes it away)
              groups                Your groups, and how many items are in each
              group <NAME> <ID...>  Put items into a group | ungroup <NAME> <ID...>  Take them out
              wait                  Wait for the next copy and print it
              status                Version, item counts, how full the history's limits are, capture statistics
              prompts [WORDS...]    Prompts you sent to Claude Code and Codex (see: bclip help prompts)
              prompt <ID>           Print one of those prompts exactly
              export <FILE>         Write the pinned and grouped items to a password-encrypted file (see: bclip help export)
              import <FILE>         Add the items of such a file (skips what the history holds)

            Freeing space when the history size budget fills up: bclip status, then bclip list --sort size,
            then bclip delete the ids you no longer need.

            Options:
              -n, --limit N         Maximum items (default 20)        --offset N  Skip N items
                  --sort S          list/search: recent (default) | size (largest first)
              -f, --filter F        {{CliCommandProcessor.FilterNames}}
              -g, --group NAME      list/search/grep: only what is in this group
              -s, --since T         Used within T (30s, 10m, 2h, 7d, 2w) or since a date/time
              -r, --recent N        Target the N-th most recent item (1 = latest) instead of an ID
              -i, --ignore-case     grep: ignore case
                  --full            list/search/grep/prompts: include full text (useful with --json)
                  --format F        get: auto | text | html | rtf | files | png | formats
              -o, --out FILE        Write what the command prints to FILE (required for images)
                  --plain           copy: plain text only
                  --remove          title: take the title away
              -t, --timeout S       wait: seconds to wait (default 60)
              -a, --agent A         prompts: claude | codex (default both)
                  --all             prompts: every send instead of one row per prompt text
                  --password-stdin  export/import: read the password from standard input (never an argument)
                  --json            Machine-readable output, errors too (for scripts and AI agents)

            Each command takes only its own options (bclip help COMMAND); with another one it does nothing.

            Exit codes: 0 ok · 1 nothing found / timeout · 2 bad usage · 3 BetterClipboard not
            reachable, command-line access off or, for wait, recording paused · 4 other error.
            """,
    };

    private static CliInvocation Build(string command, List<string> positional, Dictionary<string, string?> options, DateTimeOffset now)
    {
        var request = new CliRequest { Command = command };
        bool readStdin = false;

        switch (command)
        {
            case CliCommands.Search:
                if (positional.Count == 0)
                {
                    return Fail("search needs words to look for, e.g. bclip search invoice 2026");
                }

                request = request with { Query = string.Join(' ', positional) };
                break;

            case CliCommands.Grep:
                if (positional.Count != 1)
                {
                    return Fail(positional.Count == 0 ? "grep needs a pattern." : "grep takes one pattern; quote it if it contains spaces.");
                }

                request = request with { Query = positional[0] };
                break;

            case CliCommands.Prompts:
                // Words are optional: without them the newest prompts are listed.
                if (positional.Count > 0)
                {
                    request = request with { Query = string.Join(' ', positional) };
                }

                break;

            case CliCommands.Prompt:
                if (positional.Count != 1 || !TryId(positional[0], out long promptId))
                {
                    return Fail("prompt needs one prompt id (the numbers shown by bclip prompts).");
                }

                request = request with { Id = promptId };
                break;

            case CliCommands.Export or CliCommands.Import:
                if (positional.Count != 1)
                {
                    return Fail($"{command} needs the path of one file, e.g. bclip {command} pinned.bcpin");
                }

                request = request with { Path = positional[0] };
                break;

            case CliCommands.Put:
                readStdin = positional.Count == 0 || positional is ["-"];
                if (!readStdin)
                {
                    request = request with { Text = string.Join(' ', positional) };
                }

                break;

            case CliCommands.Title:
                // The first word is the id, unless --recent names the item.
                if (!options.ContainsKey("--recent"))
                {
                    if (positional.Count == 0)
                    {
                        return Fail("title needs an item id and the words of the title, e.g. bclip title 812 Invoice March");
                    }

                    if (!TryId(positional[0], out long titled))
                    {
                        return NoId(positional[0]);
                    }

                    request = request with { Id = titled };
                    positional.RemoveAt(0);
                }
                else if (positional.Count > 1 && TryId(positional[0], out _))
                {
                    return Fail("Give either an item id or --recent, not both. A title that begins with a number needs quotes: bclip title -r 1 \"2026 budget\"");
                }

                if (positional.Count > 0 == options.ContainsKey("--remove"))
                {
                    return Fail("title needs either the words of the title or --remove, which takes the title away.");
                }

                request = request with { Text = string.Join(' ', positional) };
                break;

            case CliCommands.Get or CliCommands.Copy or CliCommands.Pin or CliCommands.Unpin or CliCommands.Delete or CliCommands.Forget
                or CliCommands.Group or CliCommands.Ungroup:
                bool several = command is CliCommands.Delete or CliCommands.Group or CliCommands.Ungroup;
                if (command is CliCommands.Group or CliCommands.Ungroup)
                {
                    if (positional.Count == 0)
                    {
                        return Fail($"{command} needs the name of a group and the ids of the items, e.g. bclip {command} Work 812 640");
                    }

                    request = request with { Group = positional[0] };
                    positional.RemoveAt(0);
                    if (positional.Count == 0 && !options.ContainsKey("--recent"))
                    {
                        return Fail($"{command} needs the ids of the items (or --recent N). To see what is in the group: bclip list --group \"{request.Group}\"");
                    }
                }

                var ids = new List<long>(positional.Count);
                foreach (var text in positional)
                {
                    if (!TryId(text, out long id))
                    {
                        return NoId(text);
                    }

                    ids.Add(id);
                }

                if (ids.Count > 1 && !several)
                {
                    return Fail($"{command} takes at most one item id.");
                }

                request = several
                    ? request with { Ids = ids.Count > 0 ? ids : null }
                    : request with { Id = ids.Count > 0 ? ids[0] : null };
                break;

            default:
                if (positional.Count > 0)
                {
                    return Fail($"{command} takes no arguments (got '{positional[0]}').");
                }

                break;
        }

        foreach (var (name, value) in options)
        {
            switch (name)
            {
                case "--limit" when TryPositive(value, out int limit):
                    request = request with { Limit = limit };
                    break;
                case "--offset" when int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int offset):
                    request = request with { Offset = offset };
                    break;
                case "--recent" when TryPositive(value, out int recent):
                    request = request with { Recent = recent };
                    break;
                case "--timeout" when TryPositive(value, out int timeout):
                    request = request with { TimeoutSeconds = timeout };
                    break;
                case "--filter":
                    if (!CliCommandProcessor.TryParseFilter(value, out _))
                    {
                        return Fail($"Unknown filter '{value}' (use {CliCommandProcessor.FilterNames}).");
                    }

                    request = request with { Filter = value!.Trim().ToLowerInvariant() };
                    break;
                case "--since":
                    if (!TryParseSince(value!, now, out var since))
                    {
                        return Fail($"Cannot read --since '{value}' (use 30s, 10m, 2h, 7d, 2w or a date like 2026-09-25T08:00).");
                    }

                    request = request with { Since = since };
                    break;
                case "--group":
                    request = request with { Group = value, ProtocolVersion = 2 };
                    break;
                case "--format":
                    request = request with { Format = value };
                    break;
                case "--ignore-case":
                    request = request with { IgnoreCase = true };
                    break;
                case "--full":
                    request = request with { Full = true };
                    break;
                case "--plain":
                    request = request with { PlainText = true };
                    break;
                case "--agent":
                    if (!Prompts.PromptAgents.TryParse(value, out var agent))
                    {
                        return Fail($"Unknown agent '{value}' (use claude or codex).");
                    }

                    request = request with { Agent = Prompts.PromptAgents.WireName(agent) };
                    break;
                case "--all":
                    request = request with { AllSends = true };
                    break;
                case "--sort":
                    if (!TryParseSort(value, out var sort))
                    {
                        return Fail($"Unknown sort '{value}' (use recent or size).");
                    }

                    request = request with { Sort = sort };
                    break;
                case "--out" or "--json" or "--password-stdin" or "--remove":
                    break; // read above or below
                default:
                    return Fail($"Invalid value '{value}' for {name}.");
            }
        }

        if ((request.Id is not null || request.Ids is not null) && request.Recent is not null)
        {
            return Fail("Give either an item id or --recent, not both.");
        }

        return new CliInvocation
        {
            Request = request,
            OutputFile = options.GetValueOrDefault("--out"),
            ReadStdin = readStdin,
            PasswordFromStdin = options.ContainsKey("--password-stdin"),
        };
    }

    private static bool TryParseSince(string value, DateTimeOffset now, out DateTimeOffset since)
    {
        since = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        value = value.Trim();
        char unit = char.ToLowerInvariant(value[^1]);
        if (unit is 's' or 'm' or 'h' or 'd' or 'w' &&
            double.TryParse(value[..^1], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double amount) && amount >= 0)
        {
            double seconds = amount * unit switch { 's' => 1, 'm' => 60, 'h' => 3600, 'd' => 86400, _ => 7 * 86400 };
            since = seconds < (now - DateTimeOffset.MinValue).TotalSeconds ? now.AddSeconds(-seconds) : DateTimeOffset.MinValue;
            return true;
        }

        return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out since);
    }

    public static bool TryParseSort(string? value, out string sort)
    {
        sort = (value ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "recent" or "recency" or "newest" => "recent",
            "size" or "largest" or "biggest" => "size",
            _ => string.Empty,
        };
        return sort.Length > 0;
    }

    private static string Canonical(string name) => name switch
    {
        "-n" => "--limit",
        "-f" => "--filter",
        "-g" => "--group",
        "-s" => "--since",
        "-r" => "--recent",
        "-o" => "--out",
        "-t" => "--timeout",
        "-i" => "--ignore-case",
        "-a" => "--agent",
        _ => name,
    };

    private static bool TryId(string text, out long id) => long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out id) && id > 0;

    private static CliInvocation NoId(string text) => Fail($"'{text}' is not an item id (ids are the numbers shown by bclip list).");

    private static bool TryPositive(string? value, out int number) =>
        int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number) && number > 0;

    private static bool IsNegativeNumber(string token) =>
        token.Length > 1 && double.TryParse(token, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out _);

    private static CliInvocation Fail(string error) => new() { Error = error };
}
