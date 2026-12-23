using System.Globalization;
using System.Text;
using BetterClipboard.Core.Presentation;

namespace BetterClipboard.Core.Cli;

public static class CliExitCodes
{
    public const int Ok = 0;

    public const int NothingFound = 1;

    public const int Usage = 2;

    public const int Unavailable = 3;

    public const int Error = 4;

    public static int For(CliResponse response)
    {
        return response.Ok ? Ok : response.ErrorCode switch
        {
            CliErrorCodes.NotFound or CliErrorCodes.Timeout => NothingFound,
            CliErrorCodes.BadRequest => Usage,
            CliErrorCodes.Unavailable or CliErrorCodes.Paused => Unavailable,
            _ => Error,
        };
    }
}

public static class CliOutput
{
    private const int PreviewWidth = 72;

    public static string Render(string command, CliResponse response, DateTimeOffset now, bool showSizes = false)
    {
        switch (command)
        {
            case CliCommands.List or CliCommands.Search:
                return RenderTable(response.Items ?? [], now, showSizes);
            case CliCommands.Grep:
                return RenderMatches(response.Items ?? []);
            case CliCommands.Get when response.Content?.StoredFormats is { } formats:
                return string.Concat(formats.Select(format => string.Create(CultureInfo.InvariantCulture, $"{format.Name}\t{format.Bytes}\n")));
            case CliCommands.Get:
                return response.Content?.Text ?? string.Empty;
            case CliCommands.Wait:
                return response.Item?.Text ?? response.Item?.Preview ?? string.Empty;
            case CliCommands.Status when response.Status is { } status:
                return RenderStatus(status);
            case CliCommands.Prompts:
                return RenderPrompts(response.Prompts ?? [], now);
            case CliCommands.Groups:
                return string.Concat((response.Groups ?? []).Select(group => $"{group.Id,7}  {Number(group.Items) + (group.Items == 1 ? " item" : " items"),-12} {group.Name}\n"));
            case CliCommands.Prompt:
                // The prompt verbatim, like get: bclip prompt 12 > file reproduces it exactly.
                return response.Content?.Text ?? string.Empty;
            default:
                // Confirmations ("Pinned item 5.") are messages, not content: always a complete line.
                return string.IsNullOrEmpty(response.Message) ? string.Empty : response.Message + "\n";
        }
    }

    /// <summary>What a list says about itself; null when its output says it all. Not part of the output, which scripts read line by line.</summary>
    public static string? Remark(string command, CliResponse response) =>
        command is CliCommands.List or CliCommands.Search or CliCommands.Grep or CliCommands.Prompts or CliCommands.Groups ? response.Message : null;

    /// <summary>Where a page is in all the results, and how to get the next one: else an assistant takes the first page for everything.</summary>
    /// <param name="total">Null while it is not known.</param>
    public static string Place(string thing, int offset, int count, int? total, bool more)
    {
        if (count == 0)
        {
            return $"No {thing}s{(total > 0 ? $" after the first {Number(total.Value)}" : string.Empty)}.";
        }

        string rest = more ? $"; the next ones: --offset {offset + count}" : ", no more.";
        return offset == 0 && !more
            ? $"{Number(count)} {thing}{(count == 1 ? string.Empty : "s")}{rest}"
            : char.ToUpperInvariant(thing[0]) + thing[1..]
                + (count == 1 ? $" {Number(offset + 1)}" : $"s {Number(offset + 1)} to {Number(offset + count)}")
                + (total is { } all ? $" of {Number(all)}" : string.Empty) + rest;
    }

    private static string Number(long number) => number.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>The kind of a text that is nothing but paths reads "path", which tells why it is among the files.</summary>
    private static string RenderTable(IReadOnlyList<CliItem> items, DateTimeOffset now, bool showSizes = false)
    {
        var builder = new StringBuilder();
        foreach (var item in items)
        {
            // Marks what the limits never remove: deleting it makes no room for others.
            var id = item.Id.ToString(CultureInfo.InvariantCulture) + (item.Pinned ? "*" : string.Empty) + (item.Groups is > 0 ? "+" : string.Empty);
            var age = RelativeTimeFormatter.Format(item.LastUsed, now, culture: CultureInfo.InvariantCulture);
            var source = item.Source ?? string.Empty;
            var kind = item.Paths is > 0 ? "path" : item.Kind;
            var size = showSizes ? string.Create(CultureInfo.InvariantCulture, $"{FormatBytes(item.SizeBytes),9} ") : string.Empty;
            builder.Append(CultureInfo.InvariantCulture, $"{id,7}  {kind,-9} {size}{Cut(age, 14),-14} {Cut(source, 18),-18} {OneLine(item.Title is { } title ? $"[{title}] {item.Preview.TrimStart()}" : item.Preview, PreviewWidth - size.Length)}").Append('\n');
            if (item.Text is { } text)
            {
                builder.Append(Indent(text)).Append('\n');
            }
        }

        return builder.ToString();
    }

    public static string RenderPrompts(IReadOnlyList<CliPrompt> prompts, DateTimeOffset now)
    {
        var builder = new StringBuilder();
        foreach (var prompt in prompts)
        {
            // English whatever the interface language, like the history table.
            var age = RelativeTimeFormatter.Format(prompt.LastSent, now, culture: CultureInfo.InvariantCulture);
            var project = ProjectFolder(prompt.Project);
            var sends = prompt.Sends > 1 ? "×" + prompt.Sends.ToString(CultureInfo.InvariantCulture) : string.Empty;
            builder.Append(CultureInfo.InvariantCulture, $"{prompt.Id,7}  {prompt.Agent,-6} {Cut(age, 14),-14} {Cut(project, 18),-18} {sends,-5} {OneLine(prompt.Preview, PreviewWidth - 6)}").Append('\n');
            if (prompt.Text is { } text)
            {
                builder.Append(Indent(text)).Append('\n');
            }
        }

        return builder.ToString();
    }

    private static string ProjectFolder(string? project)
    {
        var trimmed = (project ?? string.Empty).TrimEnd('\\', '/');
        int cut = trimmed.LastIndexOfAny(['\\', '/']);
        return cut >= 0 ? trimmed[(cut + 1)..] : trimmed;
    }

    private static string RenderMatches(IReadOnlyList<CliItem> items)
    {
        var builder = new StringBuilder();
        foreach (var item in items)
        {
            foreach (var match in item.Matches ?? [])
            {
                builder.Append(CultureInfo.InvariantCulture, $"{item.Id}:{(match.Title == true ? "title" : match.Line.ToString(CultureInfo.InvariantCulture))}: {match.Text}").Append('\n');
            }
        }

        return builder.ToString();
    }

    public static string RenderStatus(CliStatus status)
    {
        var builder = new StringBuilder()
            .Append(CultureInfo.InvariantCulture, $"BetterClipboard {status.Version} (protocol v{status.ProtocolVersion})\n")
            .Append(CultureInfo.InvariantCulture, $"Items:    {status.Items:N0} ({status.Pinned:N0} pinned, {FormatBytes(status.TotalBytes)})\n")
            .Append(CultureInfo.InvariantCulture, $"Capture:  {(status.CapturePaused ? "paused" : "on")}\n");

        // Only when there is something to say: most people never forget anything, and a "0" line is noise.
        if (status.Forgotten > 0)
        {
            builder.Append(CultureInfo.InvariantCulture, $"Forgotten: {status.Forgotten:N0} item{(status.Forgotten == 1 ? string.Empty : "s")} never recorded (Settings › Privacy)\n");
        }

        // Only when the prompt archive holds something (it is not part of the history counts above).
        if (status.Prompts > 0)
        {
            builder.Append(CultureInfo.InvariantCulture, $"Prompts:  {status.Prompts:N0} sent to Claude Code and Codex, archived (bclip prompts)\n");
        }

        if (status.Budget is { } budget)
        {
            RenderBudget(builder, budget);
        }

        if (status.Capture is { } c)
        {
            builder.Append(CultureInfo.InvariantCulture,
                $"Listener: {c.Notifications:N0} changes announced, {c.Read:N0} read, {c.Captured:N0} recorded, {c.Superseded:N0} overwritten before read, {c.LockedOut:N0} locked out, {c.Recovered:N0} recovered by the watchdog\n");
        }

        return builder.ToString();
    }

    private static void RenderBudget(StringBuilder builder, CliBudget budget)
    {
        if (budget.BudgetBytes is { } limit)
        {
            builder.Append(CultureInfo.InvariantCulture,
                $"Budget:   {FormatBytes(budget.UsedBytes)} of {FormatBytes(limit)} used ({(budget.PercentUsed ?? 0):0.#} %); once full, pictures and files are removed first, oldest first, then text\n");
        }
        else
        {
            builder.Append(CultureInfo.InvariantCulture, $"Budget:   none ({FormatBytes(budget.UsedBytes)} stored)\n");
        }

        var count = string.Create(CultureInfo.InvariantCulture, $"{budget.CountedItems:N0} item{(budget.CountedItems == 1 ? string.Empty : "s")}");
        var kept = budget.KeepDays is { } days
            ? string.Create(CultureInfo.InvariantCulture, $"removed after {days:N0} day{(days == 1 ? string.Empty : "s")} unused")
            : "kept until a limit removes them";
        builder.Append(CultureInfo.InvariantCulture, $"Counted:  {count}, {kept}");
        if (budget.ProtectedItems > 0)
        {
            builder.Append(CultureInfo.InvariantCulture,
                $"; {budget.ProtectedItems:N0} pinned or grouped item{(budget.ProtectedItems == 1 ? string.Empty : "s")} ({FormatBytes(budget.ProtectedBytes)}) not counted");
        }

        builder.Append('\n')
            .Append(CultureInfo.InvariantCulture, $"Largest:  {FormatBytes(budget.LargestItemBytes)} (bclip list --sort size)\n")
            .Append(CultureInfo.InvariantCulture, $"On disk:  {FormatBytes(budget.DatabaseBytes)} (the history file, with its search index and thumbnails)\n");
    }

    public static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes} B"),
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB"),
        < 1024L * 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):0.#} MB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024 * 1024):0.##} GB"),
    };

    private static string OneLine(string text, int width)
    {
        var line = text.AsSpan().TrimStart();
        int newline = line.IndexOfAny('\r', '\n');
        var first = (newline >= 0 ? line[..newline] : line).ToString().Replace('\t', ' ');
        bool more = newline >= 0 && line[newline..].Trim().Length > 0;
        return Cut(first, width - (more ? 2 : 0)) + (more ? " ↵" : string.Empty);
    }

    private static string Cut(string text, int width) => text.Length <= width ? text : text[..Math.Max(0, width - 1)] + "…";

    private static string Indent(string text) =>
        string.Join('\n', text.Split('\n').Select(line => "         │ " + line.TrimEnd('\r')));
}
