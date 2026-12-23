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
        if (!TryParseFilter(request.Filter, out var filter))
        {
            return BadFilter(request.Filter);
        }

        string sort = "recent";
        if (request.Sort is not null && !CliArguments.TryParseSort(request.Sort, out sort))
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, $"Unknown sort '{request.Sort}' (use recent or size).");
        }

        var entries = await history.QueryAsync(new ClipQuery
        {
            SearchText = search,
            SearchOptions = TextSearch(),
            Filter = filter,
            Limit = request.Limit ?? DefaultLimit,
            Offset = request.Offset ?? 0,
            PinnedFirst = false,
            LargestFirst = sort == "size",
            UsedSince = request.Since,
        }, cancellationToken).ConfigureAwait(false);

        var items = new List<CliItem>(entries.Count);
        foreach (var entry in entries)
        {
            items.Add(request.Full ? ToItem(entry) with { Text = await FullTextAsync(entry).ConfigureAwait(false) } : ToItem(entry));
        }

        return search is not null && items.Count == 0
            ? CliResponse.Fail(CliErrorCodes.NotFound, $"Nothing in history matches '{search}'.") with { Items = items }
            : new CliResponse { Ok = true, Items = items };
    }

    private async Task<CliResponse> GrepAsync(CliRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(request.Query))
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, "grep needs a pattern.");
        }

        if (!TryParseFilter(request.Filter, out var filter))
        {
            return BadFilter(request.Filter);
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
        var items = new List<CliItem>();
        int scanned = 0;
        var query = new ClipQuery { Filter = filter, UsedSince = request.Since, Limit = GrepPage, PinnedFirst = false };
        try
        {
            while (items.Count < wanted && await history.GetSearchTextsAsync(query).ConfigureAwait(false) is { Count: > 0 } page)
            {
                query = query with { Offset = query.Offset + page.Count };
                foreach (var (id, indexed) in page)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    scanned++;

                    // The index holds only the beginning of a very long text.
                    var text = indexed.Length >= ContentClassifier.SearchMaxChars
                        ? await FullTextAsync(id).ConfigureAwait(false) ?? indexed
                        : indexed;
                    if (MatchLines(regex, text) is { Count: > 0 } matches && await history.GetEntryAsync(id).ConfigureAwait(false) is { } entry)
                    {
                        items.Add(ToItem(entry) with { Matches = matches, Text = request.Full ? text : null });
                        if (items.Count == wanted)
                        {
                            break;
                        }
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            return CliResponse.Fail(CliErrorCodes.BadRequest, "The pattern is too slow to evaluate (catastrophic backtracking?); simplify it.");
        }

        return items.Count == 0
            ? CliResponse.Fail(CliErrorCodes.NotFound, string.Create(CultureInfo.InvariantCulture, $"No line of {scanned:N0} items matches /{request.Query}/.")) with { Items = items, Scanned = scanned }
            : new CliResponse { Ok = true, Items = items, Scanned = scanned };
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
                ? CliResponse.Fail(CliErrorCodes.Unsupported, $"Item {entry.Id} ({KindName(entry.Kind)}) has no {format} representation. Try --format formats.") with { Item = ToItem(entry) }
                : CliResponse.Fail(CliErrorCodes.BadRequest, $"Unknown format '{request.Format}' (use auto, text, html, rtf, files, png or formats).");
        }

        return new CliResponse { Ok = true, Item = ToItem(entry), Content = content };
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
            return CliResponse.Fail(CliErrorCodes.Unsupported, $"Item {entry.Id} ({KindName(entry.Kind)}) has no plain-text form.") with { Item = ToItem(entry) };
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
            Item = ToItem(entry),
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
            : new CliResponse { Ok = true, Item = ToItem(stored), Message = $"Copied to the clipboard and saved as item {stored.Id}." };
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
        return new CliResponse { Ok = true, Item = ToItem(entry), Message = $"{(pinned ? "Pinned" : "Unpinned")} item {entry.Id}." };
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
        var ids = request.Ids ?? [];
        if (ids.Count == 0)
        {
            var (latest, failure) = await ResolveAsync(request, allowLatest: false, cancellationToken).ConfigureAwait(false);
            if (latest is null)
            {
                return failure!;
            }

            ids = [latest.Id];
        }

        var entries = new List<ClipEntry>();
        foreach (long id in ids.Distinct())
        {
            if (await history.GetEntryAsync(id).ConfigureAwait(false) is { } entry)
            {
                entries.Add(entry);
            }
        }

        var deleted = await history.DeleteAsync(ids, recycleFiles: false).ConfigureAwait(false);
        var items = entries.Where(entry => deleted.Contains(entry.Id)).Select(ToItem).ToList();
        string missing = string.Join(", ", ids.Distinct().Except(deleted).Select(id => id.ToString(CultureInfo.InvariantCulture)));
        return items.Count == 0
            ? CliResponse.Fail(CliErrorCodes.NotFound, $"Not found: {missing}.")
            : new CliResponse
            {
                Ok = true,
                Items = items,
                Message = $"Deleted {(items.Count == 1 ? $"item {items[0].Id}" : $"{items.Count} items")} ({CliOutput.FormatBytes(items.Sum(item => item.SizeBytes))})."
                    + (missing.Length > 0 ? $" Not found: {missing}." : string.Empty),
            };
    }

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
            Item = ToItem(entry),
            Message = $"Forgot item {entry.Id}{also} forever: deleted, and never recorded again. Undo in Settings › Privacy › Forgotten forever.",
        };
    }

    private async Task<CliResponse> WaitAsync(CliRequest request, CancellationToken cancellationToken)
    {
        int seconds = Math.Clamp(request.TimeoutSeconds ?? 60, 1, 3600);

        // Millisecond precision like the store, so a copy in the same millisecond as the start still counts.
        var start = DateTimeOffset.FromUnixTimeMilliseconds(time.GetUtcNow().ToUnixTimeMilliseconds());
        var arrived = new TaskCompletionSource<ClipEntry>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnChanged(object? sender, ClipChangedEventArgs e)
        {
            // Pin toggles are updates too, but they do not move LastUsed — so they are ignored.
            if (e.Entry is { } entry && (e.Kind == ClipChangeKind.Added || (e.Kind == ClipChangeKind.Updated && entry.LastUsedUtc >= start)))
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
            return new CliResponse { Ok = true, Item = ToItem(entry) with { Text = await FullTextAsync(entry).ConfigureAwait(false) } };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return CliResponse.Fail(CliErrorCodes.Timeout, $"Nothing new was copied within {seconds} s.");
        }
        finally
        {
            history.Changed -= OnChanged;
        }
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

        var rows = await history.QueryPromptsAsync(new PromptQuery
        {
            Agent = agent,
            SearchText = request.Query,
            SearchOptions = TextSearch(),
            Distinct = !request.AllSends,
            Offset = Math.Max(0, request.Offset ?? 0),
            Limit = request.Limit ?? DefaultLimit,
            SentSince = request.Since,
        }, includeText: request.Full, cancellationToken).ConfigureAwait(false);
        if (rows.Count == 0 && !string.IsNullOrWhiteSpace(request.Query))
        {
            return CliResponse.Fail(CliErrorCodes.NotFound, $"No prompt contains \"{request.Query}\".");
        }

        return new CliResponse { Ok = true, Prompts = rows.Select(ToPrompt).ToList() };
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

    private async Task<string?> FullTextAsync(ClipEntry entry) =>
        entry.Kind == ClipKind.Image ? entry.PictureText : await FullTextAsync(entry.Id).ConfigureAwait(false);

    private async Task<string?> FullTextAsync(long id)
    {
        var formats = await history.GetFormatsAsync(id).ConfigureAwait(false);
        return TextContent(formats)?.Text ?? FilesContent(formats)?.Text;
    }

    private static List<CliMatch> MatchLines(Regex regex, string text)
    {
        var matches = new List<CliMatch>();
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

    private static CliResponse BadFilter(string? filter) =>
        CliResponse.Fail(CliErrorCodes.BadRequest, $"Unknown filter '{filter}' (use {FilterNames}).");
}
