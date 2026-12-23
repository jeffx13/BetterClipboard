using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using BetterClipboard.Core.Content;
using BetterClipboard.Core.Diagnostics;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;

namespace BetterClipboard.Core.Cli;

/// <summary>
/// Answers bclip. Any program of the user may ask, also an AI agent: nothing is deleted without naming it, and what is found or
/// refused comes back as an error, never as an exception.
/// </summary>
public sealed class CliCommandProcessor
{
    private const int DefaultLimit = 20;

    public const string FilterNames = "all, pinned, text, images, links, files, run, snipping, sharex, everything, notepad++, pwsh, cmd, claude, codex";

    private const string NewGroups = "The panel makes them: right-click an item, then Groups › New group…";

    private const int GrepPage = 1000;

    /// <summary>For each line, so that a bad pattern cannot keep a processor core busy.</summary>
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);

    private static readonly SourceAppInfo CommandLineSource = new("bclip", null, "bclip");

    private const int MaxMatchLineChars = 400;

    private readonly ClipHistoryService history;
    private readonly IClipboardWriter clipboard;
    private readonly IImageExporter? images;
    private readonly Func<AppSettings> settings;
    private readonly Func<CliCaptureStats?> captureStats;
    private readonly string version;
    private readonly TimeProvider time;

    public CliCommandProcessor(
        ClipHistoryService history,
        IClipboardWriter clipboard,
        IImageExporter? images,
        Func<AppSettings> settings,
        Func<CliCaptureStats?> captureStats,
        string version,
        TimeProvider? time = null)
    {
        this.history = history;
        this.clipboard = clipboard;
        this.images = images;
        this.settings = settings;
        this.captureStats = captureStats;
        this.version = version;
        this.time = time ?? TimeProvider.System;
    }

    public async Task<CliResponse> ExecuteAsync(CliRequest request, CancellationToken cancellationToken)
    {
        if (request.ProtocolVersion != CliEndpoint.ProtocolVersion)
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest,
                $"bclip speaks protocol v{request.ProtocolVersion}, BetterClipboard {version} speaks v{CliEndpoint.ProtocolVersion}. Use the bclip that ships with the app.");
        }

        try
        {
            return (request.Command ?? string.Empty).ToLowerInvariant() switch
            {
                CliCommands.List => await ListAsync(request, search: null, cancellationToken).ConfigureAwait(false),
                CliCommands.Search => string.IsNullOrWhiteSpace(request.Query)
                    ? CliResponse.Fail(CliErrorCodes.BadRequest, "search needs text to look for.")
                    : await ListAsync(request, request.Query, cancellationToken).ConfigureAwait(false),
                CliCommands.Grep => await GrepAsync(request, cancellationToken).ConfigureAwait(false),
                CliCommands.Get => await GetAsync(request, cancellationToken).ConfigureAwait(false),
                CliCommands.Copy => await CopyAsync(request, cancellationToken).ConfigureAwait(false),
                CliCommands.Put => await PutAsync(request).ConfigureAwait(false),
                CliCommands.Pin => await SetPinnedAsync(request, pinned: true, cancellationToken).ConfigureAwait(false),
                CliCommands.Unpin => await SetPinnedAsync(request, pinned: false, cancellationToken).ConfigureAwait(false),
                CliCommands.Delete => await DeleteAsync(request, cancellationToken).ConfigureAwait(false),
                CliCommands.Forget => await ForgetAsync(request, cancellationToken).ConfigureAwait(false),
                CliCommands.Title => await SetTitleAsync(request, cancellationToken).ConfigureAwait(false),
                CliCommands.Groups => await GroupsAsync().ConfigureAwait(false),
                CliCommands.Group => await SetInGroupAsync(request, member: true, cancellationToken).ConfigureAwait(false),
                CliCommands.Ungroup => await SetInGroupAsync(request, member: false, cancellationToken).ConfigureAwait(false),
                CliCommands.Wait => await WaitAsync(request, cancellationToken).ConfigureAwait(false),
                CliCommands.Status => await StatusAsync().ConfigureAwait(false),
                CliCommands.Prompts => await PromptsAsync(request, cancellationToken).ConfigureAwait(false),
                CliCommands.Prompt => await PromptAsync(request).ConfigureAwait(false),
                CliCommands.Export or CliCommands.Import => await TransferAsync(request).ConfigureAwait(false),
                _ => CliResponse.Fail(CliErrorCodes.BadRequest, $"Unknown command '{request.Command}'. Run 'bclip help'."),
            };
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (IOException ex)
        {
            // The only I/O a command does outside SQLite is the clipboard write.
            return CliResponse.Fail(CliErrorCodes.ClipboardBusy, ex.Message);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Command-line request '{request.Command}' failed.", ex);
            return CliResponse.Fail(CliErrorCodes.Internal, $"{ex.GetType().Name}: {ex.Message}");
        }
    }

    public static CliItem ToItem(ClipEntry entry)
    {
        return new CliItem
        {
            Id = entry.Id,
            Kind = KindName(entry.Kind),
            Preview = ContentClassifier.ShortPreview(entry.Preview),
            Pinned = entry.IsPinned,
            Groups = entry.GroupIds.Count > 0 ? entry.GroupIds.Count : null,
            Source = string.IsNullOrWhiteSpace(entry.SourceAppName) ? null : entry.SourceAppName,
            SourcePath = entry.SourceAppPath,
            Origin = entry.Origin switch
            {
                ClipOrigin.WindowsHistory => "windows-history",
                ClipOrigin.WindowsPinned => "windows-pinned",
                ClipOrigin.ShareX => "sharex",
                ClipOrigin.RunDialog => "run",
                ClipOrigin.RunDialogHistory => "run-history",
                ClipOrigin.Everything => "everything",
                ClipOrigin.PowerShell => "powershell",
                ClipOrigin.Cmd => "cmd",
                ClipOrigin.ClaudeCode => "claude",
                ClipOrigin.Codex => "codex",
                ClipOrigin.WindowsScreenshot => "screenshot",
                ClipOrigin.NotepadPlusPlusTab => "notepad++-tab",
                ClipOrigin.NotepadPlusPlusFile => "notepad++-file",
                ClipOrigin.Edited => "edited",
                _ => "copied",
            },
            FirstCopied = entry.CreatedUtc,
            LastUsed = entry.LastUsedUtc,
            UseCount = entry.UseCount,
            SizeBytes = entry.SizeBytes,
            Formats = entry.FormatNames,
            ImageWidth = entry.ImageWidth,
            ImageHeight = entry.ImageHeight,
            Paths = entry.IsPathText ? entry.PathCount : null,
            LastRun = entry.LastRunUtc,
            SourceTitle = entry.SourceTitle,
            Edited = entry.EditedUtc,
            Title = entry.Title,
            File = entry.File is { } file
                ? new CliFile
                {
                    Path = file.Path,
                    Name = file.Name,
                    Extension = file.Extension.Length > 0 ? file.Extension : null,
                    Format = file.Format,
                    SizeBytes = file.SizeBytes,
                    Created = file.CreatedUtc,
                    Modified = file.ModifiedUtc,
                }
                : null,
        };
    }

    public static string KindName(ClipKind kind) => kind switch
    {
        ClipKind.RichText => "rich-text",
        ClipKind.Link => "link",
        ClipKind.Color => "color",
        ClipKind.Image => "image",
        ClipKind.Files => "files",
        _ => "text",
    };

    public static bool TryParseFilter(string? name, out ClipFilter filter)
    {
        filter = (name ?? "all").Trim().ToLowerInvariant() switch
        {
            "" or "all" => ClipFilter.All,
            "pinned" => ClipFilter.Pinned,
            "text" => ClipFilter.Text,
            "images" or "image" => ClipFilter.Images,
            "links" or "link" => ClipFilter.Links,
            "files" or "file" => ClipFilter.Files,
            "sharex" => ClipFilter.ShareX,
            "run" or "runs" => ClipFilter.Run,
            "everything" => ClipFilter.Everything,
            "pwsh" or "powershell" => ClipFilter.PowerShell,
            "cmd" => ClipFilter.Cmd,
            "claude" or "claude-code" => ClipFilter.ClaudeCode,
            "codex" => ClipFilter.Codex,
            "snipping" or "snip" or "screenshots" => ClipFilter.Snipping,
            "notepad++" or "notepadpp" or "npp" => ClipFilter.NotepadPlusPlus,
            _ => (ClipFilter)(-1),
        };
        return Enum.IsDefined(filter);
    }

    private async Task<CliResponse> ListAsync(CliRequest request, string? search, CancellationToken cancellationToken)
    {
        var (query, failure) = await ScopeAsync(request).ConfigureAwait(false);
        if (query is null)
        {
            return failure!;
        }

        string sort = "recent";
        if (request.Sort is not null && !CliArguments.TryParseSort(request.Sort, out sort))
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, $"Unknown sort '{request.Sort}' (use recent or size).");
        }

        query = query with
        {
            SearchText = search,
            SearchOptions = TextSearch(),
            Limit = request.Limit ?? DefaultLimit,
            Offset = Math.Max(0, request.Offset ?? 0),
            LargestFirst = sort == "size",
        };
        var entries = await history.QueryAsync(query, cancellationToken).ConfigureAwait(false);
        int total = await history.CountAsync(query, cancellationToken).ConfigureAwait(false);
        var items = await ItemsAsync(entries).ConfigureAwait(false);
        for (int i = 0; request.Full && i < items.Count; i++)
        {
            items[i] = items[i] with { Text = await FullTextAsync(entries[i]).ConfigureAwait(false) };
        }

        bool more = query.Offset + items.Count < total;
        return search is not null && items.Count == 0
            ? CliResponse.Fail(CliErrorCodes.NotFound, total == 0 ? $"Nothing in history matches '{search}'." : $"Only {total} items match '{search}'.") with { Items = items, Total = total, More = more }
            : new CliResponse { Ok = true, Items = items, Total = total, More = more, Message = CliOutput.Place("item", query.Offset, items.Count, total, more) };
    }

    /// <summary>What list, search and grep have in common: the filter, the group and the time.</summary>
    private async Task<(ClipQuery? Query, CliResponse? Failure)> ScopeAsync(CliRequest request)
    {
        if (!TryParseFilter(request.Filter, out var filter))
        {
            return (null, CliResponse.Fail(CliErrorCodes.BadRequest, $"Unknown filter '{request.Filter}' (use {FilterNames})."));
        }

        var query = new ClipQuery { Filter = filter, UsedSince = request.Since, PinnedFirst = false };
        if (request.Group is null)
        {
            return (query, null);
        }

        var (group, failure) = await FindGroupAsync(request.Group).ConfigureAwait(false);
        return group is null ? (null, failure) : (query with { GroupId = group.Id }, null);
    }

    private async Task<CliResponse> GrepAsync(CliRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.Query))
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, "grep needs a pattern.");
        }

        var (query, failure) = await ScopeAsync(request).ConfigureAwait(false);
        if (query is null)
        {
            return failure!;
        }

        Regex regex;
        try
        {
            var options = RegexOptions.CultureInvariant | (request.IgnoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
            regex = new Regex(request.Query, options, RegexTimeout);
        }
        catch (ArgumentException ex)
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, $"Invalid pattern: {ex.Message}");
        }

        int wanted = request.Limit ?? DefaultLimit;
        int offset = Math.Max(0, request.Offset ?? 0);
        var items = new List<CliItem>();
        int scanned = 0;
        int found = 0;
        bool more = false;
        query = query with { Limit = GrepPage };
        try
        {
            while (!more && await history.GetSearchTextsAsync(query).ConfigureAwait(false) is { Count: > 0 } page)
            {
                query = query with { Offset = query.Offset + page.Count };
                foreach (var (id, title, indexed) in page)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    scanned++;

                    // The index holds only the beginning of a very long text.
                    var text = indexed.Length >= ContentClassifier.SearchMaxChars
                        ? await FullTextAsync(id).ConfigureAwait(false) ?? indexed
                        : indexed;
                    if (MatchLines(regex, title, text) is not { Count: > 0 } matches)
                    {
                        continue;
                    }

                    if (items.Count == wanted)
                    {
                        more = true;
                        break;
                    }

                    if (++found > offset && await history.GetEntryAsync(id).ConfigureAwait(false) is { } entry)
                    {
                        items.Add(await ItemAsync(entry).ConfigureAwait(false) with { Matches = matches, Text = request.Full && text.Length > 0 ? text : null });
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException) when (items.Count == wanted)
        {
            // What was asked for is found; whoever asks for more hears that the pattern is too slow.
            more = true;
        }
        catch (RegexMatchTimeoutException)
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, "The pattern is too slow to evaluate (catastrophic backtracking?); simplify it.");
        }

        int? total = more ? null : found;
        return items.Count == 0
            ? CliResponse.Fail(CliErrorCodes.NotFound, found == 0
                ? string.Create(CultureInfo.InvariantCulture, $"Nothing in {scanned:N0} items matches /{request.Query}/.")
                : $"Only {found} items match /{request.Query}/.") with { Items = items, Total = total, More = more, Scanned = scanned }
            : new CliResponse { Ok = true, Items = items, Total = total, More = more, Scanned = scanned, Message = CliOutput.Place("item", offset, items.Count, total, more) };
    }

    private async Task<CliResponse> GetAsync(CliRequest request, CancellationToken cancellationToken)
    {
        var (entry, failure) = await ResolveAsync(request, allowLatest: true, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return failure!;
        }

        var formats = await history.GetFormatsAsync(entry.Id).ConfigureAwait(false);
        var format = (request.Format ?? "auto").Trim().ToLowerInvariant();
        CliContent? content = format switch
        {
            "auto" => entry.Kind switch
            {
                ClipKind.Image => await PngContentAsync(formats, cancellationToken).ConfigureAwait(false),
                ClipKind.Files => FilesContent(formats),
                _ => TextContent(formats) ?? HtmlContent(formats) ?? RtfContent(formats),
            },
            "text" => TextContent(formats) ?? FilesContent(formats),
            "html" => HtmlContent(formats),
            "rtf" => RtfContent(formats),
            "files" => FilesContent(formats),
            "png" or "image" => await PngContentAsync(formats, cancellationToken).ConfigureAwait(false),
            "formats" => new CliContent
            {
                Format = "formats",
                MediaType = "application/json",
                StoredFormats = formats.Select(f => new CliFormatInfo(f.Name, f.Data.Length)).ToArray(),
                Bytes = formats.Sum(f => (long)f.Data.Length),
            },
            _ => null,
        };

        if (content is null)
        {
            return format is "auto" or "text" or "html" or "rtf" or "files" or "png" or "image" or "formats"
                ? CliResponse.Fail(CliErrorCodes.Unsupported, $"Item {entry.Id} ({KindName(entry.Kind)}) has no {format} representation. Try --format formats.") with { Item = await ItemAsync(entry).ConfigureAwait(false) }
                : CliResponse.Fail(CliErrorCodes.BadRequest, $"Unknown format '{request.Format}' (use auto, text, html, rtf, files, png or formats).");
        }

        return new CliResponse { Ok = true, Item = await ItemAsync(entry).ConfigureAwait(false), Content = content };
    }

    private async Task<CliResponse> CopyAsync(CliRequest request, CancellationToken cancellationToken)
    {
        var (entry, failure) = await ResolveAsync(request, allowLatest: true, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return failure!;
        }

        var replay = ReplayFormats.Prepare(await history.GetFormatsAsync(entry.Id).ConfigureAwait(false), request.PlainText);
        if (replay.Count == 0)
        {
            return CliResponse.Fail(CliErrorCodes.Unsupported, $"Item {entry.Id} ({KindName(entry.Kind)}) has no plain-text form.") with { Item = await ItemAsync(entry).ConfigureAwait(false) };
        }

        await clipboard.WriteAsync(replay).ConfigureAwait(false);
        if (settings().MoveToTopOnPaste)
        {
            await history.MarkUsedAsync(entry.Id).ConfigureAwait(false);
            entry = await history.GetEntryAsync(entry.Id).ConfigureAwait(false) ?? entry;
        }

        return new CliResponse
        {
            Ok = true,
            Item = await ItemAsync(entry).ConfigureAwait(false),
            Message = $"Copied item {entry.Id}{(request.PlainText ? " as plain text" : string.Empty)} to the clipboard.",
        };
    }

    private async Task<CliResponse> PutAsync(CliRequest request)
    {
        if (string.IsNullOrEmpty(request.Text))
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, "put needs text: pass it as an argument or pipe it in.");
        }

        ClipFormatData[] formats = [new ClipFormatData(ClipFormatNames.UnicodeText, UnicodeTextCodec.Encode(request.Text))];
        await clipboard.WriteAsync(formats).ConfigureAwait(false);

        // The monitor skips what this app writes itself, so the text is recorded here.
        var stored = await history.AddAsync(new ClipCapture
        {
            Formats = formats,
            CapturedAtUtc = time.GetUtcNow(),
            Source = CommandLineSource,
            Origin = ClipOrigin.Captured,
        }).ConfigureAwait(false);

        return stored is null
            ? new CliResponse { Ok = true, Message = "Copied to the clipboard (not saved to history: capture is paused, the text exceeds the size limit, it is only whitespace, or it was forgotten forever)." }
            : new CliResponse { Ok = true, Item = await ItemAsync(stored).ConfigureAwait(false), Message = $"Copied to the clipboard and saved as item {stored.Id}." };
    }

    private async Task<CliResponse> SetPinnedAsync(CliRequest request, bool pinned, CancellationToken cancellationToken)
    {
        var (entry, failure) = await ResolveAsync(request, allowLatest: true, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return failure!;
        }

        await history.SetPinnedAsync(entry.Id, pinned).ConfigureAwait(false);
        entry = await history.GetEntryAsync(entry.Id).ConfigureAwait(false) ?? entry;
        return new CliResponse { Ok = true, Item = await ItemAsync(entry).ConfigureAwait(false), Message = $"{(pinned ? "Pinned" : "Unpinned")} item {entry.Id}." };
    }

    private async Task<CliResponse> TransferAsync(CliRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.Path) || !System.IO.Path.IsPathFullyQualified(request.Path))
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, $"{request.Command} needs the path of a file.");
        }

        if (string.IsNullOrEmpty(request.Password))
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, PinnedTransferException.MessageOf(PinnedTransferError.NoPassword));
        }

        try
        {
            if (request.Command == CliCommands.Export)
            {
                int count = await history.ExportPinnedAsync(request.Path, request.Password).ConfigureAwait(false);
                return count == 0
                    ? CliResponse.Fail(CliErrorCodes.NotFound, "Nothing to export: no item is pinned or in a group.")
                    : new CliResponse { Ok = true, Message = $"Exported {count:N0} {(count == 1 ? "item" : "items")} to {request.Path}." };
            }

            var result = await history.ImportPinnedAsync(request.Path, request.Password).ConfigureAwait(false);
            return new CliResponse
            {
                Ok = true,
                Message = $"Imported {result.Added:N0} {(result.Added == 1 ? "item" : "items")}; {result.Skipped + result.Updated:N0} already in the history"
                    + (result.Forgotten > 0 ? $"; {result.Forgotten:N0} left out because {(result.Forgotten == 1 ? "it was" : "they were")} forgotten forever." : "."),
            };
        }
        catch (Exception ex) when (ex is PinnedTransferException or IOException or UnauthorizedAccessException)
        {
            return CliResponse.Fail(CliErrorCodes.TransferFailed, ex.Message);
        }
    }

    private async Task<CliResponse> DeleteAsync(CliRequest request, CancellationToken cancellationToken)
    {
        var (entries, missing, failure) = await ResolveSeveralAsync(request, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var items = await ItemsAsync(entries).ConfigureAwait(false);
        var deleted = await history.DeleteAsync(entries.Select(entry => entry.Id).ToList(), recycleFiles: false).ConfigureAwait(false);
        missing.AddRange(items.Select(item => item.Id).Except(deleted));
        items.RemoveAll(item => !deleted.Contains(item.Id));
        return items.Count == 0
            ? CliResponse.Fail(CliErrorCodes.NotFound, $"Not found: {string.Join(", ", missing)}.")
            : new CliResponse
            {
                Ok = true,
                Items = items,
                Message = $"Deleted {Counted(items.ConvertAll(item => item.Id))} ({CliOutput.FormatBytes(items.Sum(item => item.SizeBytes))})."
                    + (missing.Count > 0 ? $" Not found: {string.Join(", ", missing)}." : string.Empty),
            };
    }

    private async Task<CliResponse> SetTitleAsync(CliRequest request, CancellationToken cancellationToken)
    {
        if (request.Text is null)
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, "title needs the words of the title.");
        }

        var (entry, failure) = await ResolveAsync(request, allowLatest: false, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return failure!;
        }

        entry = await history.SetTitleAsync(entry.Id, request.Text).ConfigureAwait(false) ?? entry;
        return new CliResponse
        {
            Ok = true,
            Item = await ItemAsync(entry).ConfigureAwait(false),
            Message = entry.Title is { } title ? $"Item {entry.Id} has the title \"{title}\" now." : $"Item {entry.Id} has no title now.",
        };
    }

    private async Task<CliResponse> GroupsAsync()
    {
        var groups = await history.GetGroupsAsync().ConfigureAwait(false);
        return new CliResponse
        {
            Ok = true,
            Groups = groups.Select(group => new CliGroup(group.Id, group.Name, group.ItemCount)).ToList(),
            Message = groups.Count == 0 ? $"There are no groups yet. {NewGroups}" : null,
        };
    }

    private async Task<CliResponse> SetInGroupAsync(CliRequest request, bool member, CancellationToken cancellationToken)
    {
        var (group, unknown) = await FindGroupAsync(request.Group).ConfigureAwait(false);
        if (group is null)
        {
            return unknown!;
        }

        var (entries, missing, failure) = await ResolveSeveralAsync(request, cancellationToken).ConfigureAwait(false);
        if (failure is not null)
        {
            return failure;
        }

        var changing = entries.Where(entry => entry.GroupIds.Contains(group.Id) != member).Select(entry => entry.Id).ToList();
        var asBefore = entries.Select(entry => entry.Id).Except(changing).ToList();
        if (member)
        {
            await history.AddToGroupAsync(changing, group.Id).ConfigureAwait(false);
        }
        else
        {
            foreach (long id in changing)
            {
                await history.RemoveFromGroupAsync(id, group.Id).ConfigureAwait(false);
            }
        }

        for (int i = 0; i < entries.Count; i++)
        {
            entries[i] = await history.GetEntryAsync(entries[i].Id).ConfigureAwait(false) ?? entries[i];
        }

        string[] said =
        [
            changing.Count == 0 ? string.Empty : $"{(member ? "Put" : "Took")} {Counted(changing)} {(member ? "into" : "out of")} the group \"{group.Name}\".",
            asBefore.Count == 0 ? string.Empty : $"{(member ? "Already" : "Not")} in the group \"{group.Name}\": {string.Join(", ", asBefore)}.",
            missing.Count == 0 ? string.Empty : $"Not found: {string.Join(", ", missing)}.",
        ];
        return new CliResponse { Ok = true, Items = await ItemsAsync(entries).ConfigureAwait(false), Message = string.Join(' ', said.Where(part => part.Length > 0)) };
    }

    /// <summary>A group by its name, or by its id, because two groups can have the same name.</summary>
    private async Task<(ClipGroup? Group, CliResponse? Failure)> FindGroupAsync(string? name)
    {
        string wanted = (name ?? string.Empty).Trim();
        Func<ClipGroup, bool>[] ways =
        [
            group => group.Name == wanted,
            group => string.Equals(group.Name, wanted, StringComparison.OrdinalIgnoreCase),
            group => group.Id.ToString(CultureInfo.InvariantCulture) == wanted,
        ];
        var groups = await history.GetGroupsAsync().ConfigureAwait(false);
        var found = ways.Select(way => groups.Where(way).ToList()).FirstOrDefault(named => named.Count > 0) ?? [];
        return found.Count == 1
            ? (found[0], null)
            : (null, CliResponse.Fail(CliErrorCodes.BadRequest,
                found.Count > 1 ? $"{found.Count} groups are called '{wanted}'. Use the id of one instead ({string.Join(", ", found.Select(group => group.Id))}); bclip groups shows them."
                : groups.Count == 0 ? $"Unknown group '{wanted}': there are no groups yet. {NewGroups}"
                : $"Unknown group '{wanted}' (use {string.Join(", ", groups.Select(group => group.Name))})."));
    }

    private static string Counted(IReadOnlyList<long> ids) => ids.Count == 1 ? $"item {ids[0]}" : $"{ids.Count} items";

    private async Task<CliResponse> ForgetAsync(CliRequest request, CancellationToken cancellationToken)
    {
        var (entry, failure) = await ResolveAsync(request, allowLatest: false, cancellationToken).ConfigureAwait(false);
        if (entry is null)
        {
            return failure!;
        }

        var result = await history.ForgetAsync(entry.Id, recycleFiles: false).ConfigureAwait(false);
        if (result is null)
        {
            // Deleted (or pruned) between the lookup and the queued forget.
            return CliResponse.Fail(CliErrorCodes.NotFound, $"There is no history item {entry.Id}.");
        }

        int lookAlikes = result.RemovedIds.Count - 1;
        var also = lookAlikes switch
        {
            0 => string.Empty,
            1 => " (and 1 look-alike copy)",
            _ => $" (and {lookAlikes} look-alike copies)",
        };
        return new CliResponse
        {
            Ok = true,
            Item = await ItemAsync(entry).ConfigureAwait(false),
            Message = $"Forgot item {entry.Id}{also} forever: deleted, and never recorded again. Undo in Settings › Privacy › Forgotten forever.",
        };
    }

    private async Task<CliResponse> WaitAsync(CliRequest request, CancellationToken cancellationToken)
    {
        if (settings().IsCapturePaused)
        {
            return Paused();
        }

        int seconds = Math.Clamp(request.TimeoutSeconds ?? 60, 1, 3600);
        var arrived = new TaskCompletionSource<ClipEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, ClipChangedEventArgs e)
        {
            // Read from the clipboard, or put there by another bclip: a paste, a command run with Win+R or a Notepad++ tab is no copy.
            if (e is { Entry: { } entry, Capture: { } copy } && (copy.ClipboardSequence is not null || copy.Source == CommandLineSource))
            {
                arrived.TrySetResult(entry);
            }
        }

        history.Changed += OnChanged;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(seconds));
            var entry = await arrived.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            return new CliResponse { Ok = true, Item = await ItemAsync(entry).ConfigureAwait(false) with { Text = await FullTextAsync(entry).ConfigureAwait(false) } };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return settings().IsCapturePaused ? Paused() : CliResponse.Fail(CliErrorCodes.Timeout, $"Nothing new was copied within {seconds} s.");
        }
        finally
        {
            history.Changed -= OnChanged;
        }

        static CliResponse Paused() => CliResponse.Fail(CliErrorCodes.Paused, "Recording is paused, so no copy arrives here. Resume it in the panel or in the tray icon's menu, then wait again.");
    }

    private async Task<CliResponse> StatusAsync()
    {
        var stats = await history.GetStatsAsync().ConfigureAwait(false);
        var prompts = await history.GetPromptStatsAsync(null).ConfigureAwait(false);
        var retention = await history.GetRetentionStatsAsync().ConfigureAwait(false);
        var current = settings();
        return new CliResponse
        {
            Ok = true,
            Status = new CliStatus
            {
                Version = version,
                Items = stats.Count,
                Pinned = stats.PinnedCount,
                TotalBytes = stats.TotalBytes,
                Forgotten = stats.ForgottenCount,
                CapturePaused = current.IsCapturePaused,
                Capture = captureStats(),
                Prompts = prompts.Sends,
                Budget = ToBudget(retention, current),
            },
        };
    }

    /// <summary>Limits that are off are left out: a 0 would read as a full budget.</summary>
    private static CliBudget ToBudget(RetentionStats retention, AppSettings current)
    {
        long? budget = current.MaxTotalSizeMB > 0 ? current.MaxTotalSizeMB * 1024L * 1024L : null;
        return new CliBudget
        {
            UsedBytes = retention.CountedBytes,
            BudgetBytes = budget,
            PercentUsed = budget is { } bytes ? Math.Round(100.0 * retention.CountedBytes / bytes, 1) : null,
            CountedItems = retention.CountedItems,
            ProtectedItems = retention.ProtectedItems,
            ProtectedBytes = retention.ProtectedBytes,
            KeepDays = current.RetentionDays > 0 ? current.RetentionDays : null,
            LargestItemBytes = retention.LargestItemBytes,
            DatabaseBytes = retention.DatabaseBytes,
        };
    }

    private async Task<CliResponse> PromptsAsync(CliRequest request, CancellationToken cancellationToken)
    {
        PromptAgent? agent = null;
        if (request.Agent is not null)
        {
            if (!PromptAgents.TryParse(request.Agent, out var parsed))
            {
                return CliResponse.Fail(CliErrorCodes.BadRequest, $"Unknown agent '{request.Agent}' (use claude or codex).");
            }

            agent = parsed;
        }

        var query = new PromptQuery
        {
            Agent = agent,
            SearchText = request.Query,
            SearchOptions = TextSearch(),
            Distinct = !request.AllSends,
            Offset = Math.Max(0, request.Offset ?? 0),
            Limit = request.Limit ?? DefaultLimit,
            SentSince = request.Since,
        };
        var rows = await history.QueryPromptsAsync(query, includeText: request.Full, cancellationToken).ConfigureAwait(false);
        int total = await history.CountPromptsAsync(query, cancellationToken).ConfigureAwait(false);
        bool more = query.Offset + rows.Count < total;
        if (rows.Count == 0 && !string.IsNullOrWhiteSpace(request.Query))
        {
            return CliResponse.Fail(CliErrorCodes.NotFound, total == 0 ? $"No prompt contains \"{request.Query}\"." : $"Only {total} prompts contain \"{request.Query}\".") with { Total = total, More = more };
        }

        return new CliResponse { Ok = true, Prompts = rows.Select(ToPrompt).ToList(), Total = total, More = more, Message = CliOutput.Place("prompt", query.Offset, rows.Count, total, more) };
    }

    private SearchOptions TextSearch() => settings().SearchPinyin ? SearchOptions.Pinyin : SearchOptions.None;

    private async Task<CliResponse> PromptAsync(CliRequest request)
    {
        if (request.Id is not { } id || id <= 0)
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, "prompt needs a prompt id (the numbers shown by bclip prompts).");
        }

        if (await history.GetPromptAsync(id).ConfigureAwait(false) is not { Text: { } text } prompt)
        {
            return CliResponse.Fail(CliErrorCodes.NotFound, $"No prompt {id} (deleted, or not an id from bclip prompts).");
        }

        return new CliResponse
        {
            Ok = true,
            Prompts = [ToPrompt(prompt)],
            Content = new CliContent { Format = "text", MediaType = "text/plain", Text = text, Bytes = Encoding.UTF8.GetByteCount(text) },
        };
    }

    private static CliPrompt ToPrompt(PromptSummary prompt)
    {
        return new CliPrompt
        {
            Id = prompt.Id,
            Agent = PromptAgents.WireName(prompt.Agent),
            Preview = ContentClassifier.ShortPreview(prompt.Preview),
            Text = prompt.Text,
            LastSent = prompt.LastSentUtc,
            FirstSent = prompt.FirstSentUtc,
            Sends = prompt.Sends,
            Project = prompt.Project,
            Session = prompt.SessionId,
            Images = prompt.ImageCount > 0 ? prompt.ImageCount : null,
            Command = prompt.IsCommand,
            Length = prompt.TextLength,
        };
    }

    private async Task<(ClipEntry? Entry, CliResponse? Failure)> ResolveAsync(CliRequest request, bool allowLatest, CancellationToken cancellationToken)
    {
        if (request.Id is { } id)
        {
            var entry = await history.GetEntryAsync(id).ConfigureAwait(false);
            return entry is null ? (null, CliResponse.Fail(CliErrorCodes.NotFound, $"There is no history item {id}.")) : (entry, null);
        }

        if (request.Recent is null && !allowLatest)
        {
            return (null, CliResponse.Fail(CliErrorCodes.BadRequest, $"{request.Command} needs an item id (or --recent N)."));
        }

        int recent = request.Recent ?? 1;
        if (recent < 1)
        {
            return (null, CliResponse.Fail(CliErrorCodes.BadRequest, "--recent counts from 1 (the latest item)."));
        }

        var page = await history.QueryAsync(new ClipQuery { Limit = 1, Offset = recent - 1, PinnedFirst = false }, cancellationToken).ConfigureAwait(false);
        return page.Count == 0
            ? (null, CliResponse.Fail(CliErrorCodes.NotFound, recent == 1 ? "History is empty." : $"History has fewer than {recent} items."))
            : (page[0], null);
    }

    /// <summary>What <c>Ids</c> or <c>Recent</c> names, and the ids that name nothing. Fails when nothing is there.</summary>
    private async Task<(List<ClipEntry> Entries, List<long> Missing, CliResponse? Failure)> ResolveSeveralAsync(CliRequest request, CancellationToken cancellationToken)
    {
        if (request.Ids is not { Count: > 0 } ids)
        {
            var (latest, failure) = await ResolveAsync(request, allowLatest: false, cancellationToken).ConfigureAwait(false);
            return (latest is null ? [] : [latest], [], failure);
        }

        List<ClipEntry> entries = [];
        List<long> missing = [];
        foreach (long id in ids.Distinct())
        {
            if (await history.GetEntryAsync(id).ConfigureAwait(false) is { } entry)
            {
                entries.Add(entry);
            }
            else
            {
                missing.Add(id);
            }
        }

        return (entries, missing, entries.Count > 0 ? null : CliResponse.Fail(CliErrorCodes.NotFound, $"Not found: {string.Join(", ", missing)}."));
    }

    private async Task<CliItem> ItemAsync(ClipEntry entry) => (await ItemsAsync([entry]).ConfigureAwait(false))[0];

    /// <summary>Entries with the names of their groups.</summary>
    private async Task<List<CliItem>> ItemsAsync(IReadOnlyList<ClipEntry> entries)
    {
        var groups = entries.Any(entry => entry.GroupIds.Count > 0) ? await history.GetGroupsAsync().ConfigureAwait(false) : [];
        return entries.Select(entry => entry.GroupIds.Count == 0
            ? ToItem(entry)
            : ToItem(entry) with { GroupNames = groups.Where(group => entry.GroupIds.Contains(group.Id)).Select(group => group.Name).ToList() }).ToList();
    }

    private async Task<string?> FullTextAsync(ClipEntry entry) =>
        entry.Kind == ClipKind.Image ? entry.PictureText : await FullTextAsync(entry.Id).ConfigureAwait(false);

    private async Task<string?> FullTextAsync(long id)
    {
        var formats = await history.GetFormatsAsync(id).ConfigureAwait(false);
        return TextContent(formats)?.Text ?? FilesContent(formats)?.Text;
    }

    private static List<CliMatch> MatchLines(Regex regex, string? title, string text)
    {
        var matches = new List<CliMatch>();
        if (title is not null && regex.IsMatch(title))
        {
            matches.Add(new CliMatch(0, title, Title: true));
        }

        int lineNumber = 0;
        foreach (var rawLine in text.AsSpan().EnumerateLines())
        {
            lineNumber++;
            if (regex.IsMatch(rawLine))
            {
                var line = rawLine.ToString();
                matches.Add(new CliMatch(lineNumber, line.Length > MaxMatchLineChars ? line[..MaxMatchLineChars] + "…" : line));
            }
        }

        return matches;
    }

    private static CliContent? TextContent(IReadOnlyList<ClipFormatData> formats)
    {
        var format = formats.FirstOrDefault(f => f.Name == ClipFormatNames.UnicodeText);
        var text = format is null ? null : UnicodeTextCodec.Decode(format.Data);
        return string.IsNullOrEmpty(text) ? null : new CliContent { Format = "text", MediaType = "text/plain", Text = text, Bytes = Encoding.UTF8.GetByteCount(text) };
    }

    private static CliContent? HtmlContent(IReadOnlyList<ClipFormatData> formats)
    {
        var format = formats.FirstOrDefault(f => f.Name == ClipFormatNames.Html);
        if (format is null)
        {
            return null;
        }

        var html = HtmlClipboardFormat.ExtractFragment(format.Data);
        return new CliContent { Format = "html", MediaType = "text/html", Text = html, Bytes = Encoding.UTF8.GetByteCount(html) };
    }

    private static CliContent? RtfContent(IReadOnlyList<ClipFormatData> formats)
    {
        var format = formats.FirstOrDefault(f => f.Name == ClipFormatNames.Rtf);
        if (format is null)
        {
            return null;
        }

        // RTF is 7-bit with escapes; Latin-1 maps every byte to the same code point, losslessly.
        var rtf = Encoding.Latin1.GetString(format.Data).TrimEnd('\0');
        return new CliContent { Format = "rtf", MediaType = "text/rtf", Text = rtf, Bytes = format.Data.Length };
    }

    private static CliContent? FilesContent(IReadOnlyList<ClipFormatData> formats)
    {
        var format = formats.FirstOrDefault(f => f.Name == ClipFormatNames.HDrop);
        if (format is null || DropFilesCodec.Decode(format.Data) is not { Count: > 0 } paths)
        {
            return null;
        }

        var text = string.Join('\n', paths);
        return new CliContent { Format = "files", MediaType = "text/uri-list", Files = paths, Text = text, Bytes = Encoding.UTF8.GetByteCount(text) };
    }

    private async Task<CliContent?> PngContentAsync(IReadOnlyList<ClipFormatData> formats, CancellationToken cancellationToken)
    {
        var png = formats.FirstOrDefault(f => f.Name is ClipFormatNames.Png or ClipFormatNames.PngMime)?.Data;
        if (png is null && images is not null)
        {
            png = await images.ToPngAsync(formats, cancellationToken).ConfigureAwait(false);
        }

        return png is null
            ? null
            : new CliContent { Format = "png", MediaType = "image/png", DataBase64 = Convert.ToBase64String(png), Bytes = png.Length };
    }
}
