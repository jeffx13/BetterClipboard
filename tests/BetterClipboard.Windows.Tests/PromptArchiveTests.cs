using System.Text;
using BetterClipboard.Core.Prompts;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Integrations;
using ZstdSharp;

namespace BetterClipboard.Windows.Tests;

public sealed class PromptArchiveTests : IAsyncLifetime
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(15);

    private readonly TempDirectory temp = new();
    private CaptureRules rules = new() { Retention = RetentionPolicy.Unlimited };
    private ClipStore store = null!;
    private ClipHistoryService history = null!;

    private string ClaudeRoot => Path.Combine(temp.Path, ".claude");

    private string CodexRoot => Path.Combine(temp.Path, ".codex");

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(ClaudeRoot);
        Directory.CreateDirectory(CodexRoot);
        store = temp.OpenStore();
        history = new ClipHistoryService(store, null, () => rules);
        history.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await history.DisposeAsync();
        temp.Dispose();
    }

    [Fact]
    public async Task Claude_ImportsThenFollowsAppends()
    {
        Directory.CreateDirectory(Path.Combine(ClaudeRoot, "paste-cache"));
        await File.WriteAllTextAsync(Path.Combine(ClaudeRoot, "paste-cache", "0123456789abcdef.txt"), "BC-TEST pasted\nlines");
        AppendLines(Path.Combine(ClaudeRoot, "history.jsonl"),
            ClaudeLine("BC-TEST first", 1_000, "s-1"),
            ClaudeLine("BC-TEST with [Pasted text #1 +2 lines]", 2_000, "s-1", """{"1":{"id":1,"type":"text","contentHash":"0123456789abcdef"}}"""));

        await using var reader = new AgentPromptsIntegration(history, new ClaudeCodePromptSource(ClaudeRoot)) { LowPriority = false };
        await reader.SetEnabledAsync(true);
        await Wait.UntilAsync(() => store.GetPromptStats(PromptAgent.ClaudeCode).Sends == 2);
        await Wait.UntilAsync(() => store.GetStateValue(PromptArchiveState.ImportedStateName(PromptAgent.ClaudeCode)) is not null);
        Assert.Contains(Texts(PromptAgent.ClaudeCode), t => t == "BC-TEST with BC-TEST pasted\nlines");

        // Claude Code opens, appends and closes: the watcher sees it without any poll or catch-up.
        AppendLines(Path.Combine(ClaudeRoot, "history.jsonl"), ClaudeLine("BC-TEST live", 3_000, "s-2"));
        await Wait.UntilAsync(() => store.GetPromptStats(PromptAgent.ClaudeCode).Sends == 3);
    }

    [Fact]
    public async Task Claude_PruneByRenameOver_StoresNothingTwice()
    {
        var path = Path.Combine(ClaudeRoot, "history.jsonl");
        AppendLines(path, ClaudeLine("BC-TEST old 1", 1_000, "s"), ClaudeLine("BC-TEST old 2", 2_000, "s"), ClaudeLine("BC-TEST kept 3", 3_000, "s"));
        await using var reader = new AgentPromptsIntegration(history, new ClaudeCodePromptSource(ClaudeRoot)) { LowPriority = false };
        await reader.SetEnabledAsync(true);
        await Wait.UntilAsync(() => store.GetPromptStats(PromptAgent.ClaudeCode).Sends == 3);

        var staging = path + ".staging";
        AppendLines(staging, ClaudeLine("BC-TEST kept 3", 3_000, "s"), ClaudeLine("BC-TEST new 4", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), "s"));
        File.Move(staging, path, overwrite: true);
        await Wait.UntilAsync(() => store.GetPromptStats(PromptAgent.ClaudeCode).Sends == 4);
        await reader.CatchUpAsync(Deadline);
        Assert.Equal(4, store.GetPromptStats(PromptAgent.ClaudeCode).Sends);
        Assert.Equal(1, Assert.Single(store.GetPromptFiles(PromptAgent.ClaudeCode)).Checkpoint.Rewrites);
    }

    [Fact]
    public async Task Codex_ArchivesTheUsersThreadsOnly()
    {
        var day = Path.Combine(CodexRoot, "sessions", "2026", "09", "30");
        Directory.CreateDirectory(day);
        var at = new DateTimeOffset(2026, 9, 30, 7, 0, 0, TimeSpan.Zero);
        AppendLines(Path.Combine(day, RolloutName("01a0f082-0630-7d50-a1b2-c3d4e5f6a7b8")),
            Meta("01a0f082-0630-7d50-a1b2-c3d4e5f6a7b8", "\"vscode\"", "user", at),
            UserMessage("item-1", "BC-TEST mine", at.AddSeconds(5)),
            """{"timestamp":"2026-09-30T07:00:06.000Z","type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"<environment_context>BC-TEST</environment_context>"}]}}""");
        AppendLines(Path.Combine(day, RolloutName("01a0f082-0630-7d50-a1b2-c3d4e5f6a7b9")),
            Meta("01a0f082-0630-7d50-a1b2-c3d4e5f6a7b9", """{"subagent":{"thread_spawn":{"parent_thread_id":"p","depth":1}}}""", "subagent", at),
            UserMessage("item-1", "BC-TEST written by an agent", at.AddSeconds(5)));
        AppendLines(Path.Combine(day, RolloutName("01a0f082-0630-7d50-a1b2-c3d4e5f6a7ba")),
            Meta("01a0f082-0630-7d50-a1b2-c3d4e5f6a7ba", "\"exec\"", "user", at),
            UserMessage("item-9", "BC-TEST exec run", at.AddSeconds(5)));
        AppendLines(Path.Combine(CodexRoot, "history.jsonl"),
            $$"""{"session_id":"01a0f082-0630-7d50-a1b2-c3d4e5f6a7b8","ts":{{at.AddSeconds(4).ToUnixTimeSeconds()}},"text":"BC-TEST mine"}""",
            $$"""{"session_id":"01a0f082-0630-7d50-a1b2-c3d4e5f6a7b8","ts":{{at.AddSeconds(30).ToUnixTimeSeconds()}},"text":"/status"}""");

        await using var reader = new AgentPromptsIntegration(history, new CodexPromptSource(CodexRoot)) { LowPriority = false };
        await reader.SetEnabledAsync(true);
        await Wait.UntilAsync(() => store.GetStateValue(PromptArchiveState.ImportedStateName(PromptAgent.Codex)) is not null);
        Assert.Equal(["/status", "BC-TEST mine"], Texts(PromptAgent.Codex));
        var mine = store.QueryPrompts(new PromptQuery { Agent = PromptAgent.Codex, SearchText = "mine" }, includeText: false, CancellationToken.None).Single();
        Assert.Equal(1, mine.Sends);
        Assert.Equal(at.AddSeconds(4), mine.LastSentUtc);
    }

    /// <summary>Codex keeps a session file open while it appends: no notification comes, and the folder shows the old size.</summary>
    [Fact]
    public async Task Codex_AFileKeptOpenForAppending_IsFoundByThePoll()
    {
        var day = Directory.CreateDirectory(Path.Combine(CodexRoot, "sessions", "2026", "10", "01")).FullName;
        var id = "01a0f082-0630-7d50-a1b2-c3d4e5f6a7c1";
        var path = Path.Combine(day, RolloutName(id));
        var now = DateTimeOffset.UtcNow;
        await using var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        Write(writer, Meta(id, "\"vscode\"", "user", now), UserMessage("item-1", "BC-TEST before", now));

        await using var reader = new AgentPromptsIntegration(history, new CodexPromptSource(CodexRoot)) { LowPriority = false };
        await reader.SetEnabledAsync(true);
        await Wait.UntilAsync(() => Texts(PromptAgent.Codex).Contains("BC-TEST before"));

        Write(writer, UserMessage("item-2", "BC-TEST while open", now.AddSeconds(1)));
        await reader.CatchUpAsync(Deadline);
        await Wait.UntilAsync(() => Texts(PromptAgent.Codex).Contains("BC-TEST while open"));
        Assert.Equal(2, store.GetPromptStats(PromptAgent.Codex).Sends);
    }

    [Fact]
    public async Task Codex_MovesAndCompression_StoreNothingTwice()
    {
        var day = Directory.CreateDirectory(Path.Combine(CodexRoot, "sessions", "2026", "09", "01")).FullName;
        var archived = Directory.CreateDirectory(Path.Combine(CodexRoot, "archived_sessions")).FullName;
        var id = "01a0f082-0630-7d50-a1b2-c3d4e5f6a7d1";
        var at = new DateTimeOffset(2026, 9, 1, 8, 0, 0, TimeSpan.Zero);
        var lines = new[] { Meta(id, "\"cli\"", null, at), UserMessage("1", "BC-TEST one", at), UserMessage("2", "BC-TEST two", at.AddMinutes(1)) };
        var plain = Path.Combine(day, RolloutName(id));
        AppendLines(plain, lines);

        await using var reader = new AgentPromptsIntegration(history, new CodexPromptSource(CodexRoot)) { LowPriority = false };
        await reader.SetEnabledAsync(true);
        await Wait.UntilAsync(() => store.GetPromptStats(PromptAgent.Codex).Sends == 2);

        // Archived: moved to the flat archive folder.
        var moved = Path.Combine(archived, RolloutName(id));
        File.Move(plain, moved);
        await Wait.UntilAsync(() => store.GetPromptFiles(PromptAgent.Codex).Single().Path == moved);

        // Compressed (cold), with a prompt the plain file never had: only that one is new.
        var compressed = moved + ".zst";
        await using (var output = File.Create(compressed))
        await using (var zstd = new CompressionStream(output, level: 3))
        {
            zstd.Write(Encoding.UTF8.GetBytes(string.Join('\n', [.. lines, UserMessage("3", "BC-TEST three", at.AddMinutes(2))]) + "\n"));
        }

        File.Delete(moved);
        await Wait.UntilAsync(() => store.GetPromptStats(PromptAgent.Codex).Sends == 3);
        await reader.CatchUpAsync(Deadline);
        Assert.Equal(["BC-TEST one", "BC-TEST three", "BC-TEST two"], Texts(PromptAgent.Codex).Order());
        Assert.Single(store.GetPromptFiles(PromptAgent.Codex));
    }

    [Fact]
    public async Task Codex_HistoryLockedByAWriter_IsReadOnceUnlocked()
    {
        var path = Path.Combine(CodexRoot, "history.jsonl");
        AppendLines(path, """{"session_id":"t","ts":1780000000,"text":"BC-TEST locked"}""");
        using (var locker = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
        {
            locker.Lock(0, locker.Length);
            var source = new CodexPromptSource(CodexRoot);
            var attempts = 0;
            var read = Task.Run(() => PromptFileAccess.WithLockRetries(() =>
            {
                Interlocked.Increment(ref attempts);
                using var stream = PromptFileAccess.OpenShared(path);
                var bytes = new byte[stream.Length];
                stream.ReadExactly(bytes);
                return bytes.Length;
            }, CancellationToken.None));

            // Waited for here, without an await: the unlock must follow the second attempt at once.
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref attempts) >= 2 || read.IsCompleted, TimeSpan.FromSeconds(30)));
            Assert.False(read.IsCompleted);
            locker.Unlock(0, locker.Length);
            Assert.True(await read > 0);
            Assert.True(source.HasData());
        }
    }

    [Fact]
    public async Task PauseAndOffOn()
    {
        var path = Path.Combine(ClaudeRoot, "history.jsonl");
        rules = rules with { IsPaused = true };
        AppendLines(path, ClaudeLine("BC-TEST imported while paused", 1_000, "s"));
        await using var reader = new AgentPromptsIntegration(history, new ClaudeCodePromptSource(ClaudeRoot)) { LowPriority = false };
        await reader.SetEnabledAsync(true);
        await Wait.UntilAsync(() => store.GetStateValue(PromptArchiveState.ImportedStateName(PromptAgent.ClaudeCode)) is not null);
        Assert.Equal(["BC-TEST imported while paused"], Texts(PromptAgent.ClaudeCode));

        AppendLines(path, ClaudeLine("BC-TEST sent while paused", 2_000, "s"));
        await Wait.UntilAsync(() => store.GetPromptFiles(PromptAgent.ClaudeCode).Single().Checkpoint.Offset == new FileInfo(path).Length);
        Assert.Equal(["BC-TEST imported while paused"], Texts(PromptAgent.ClaudeCode));

        rules = rules with { IsPaused = false };
        await reader.SetEnabledAsync(false);
        AppendLines(path, ClaudeLine("BC-TEST sent while off", 3_000, "s"));
        await Task.Delay(500);
        Assert.Equal(1, store.GetPromptStats(PromptAgent.ClaudeCode).Sends);

        await reader.SetEnabledAsync(true);
        await Wait.UntilAsync(() => store.GetPromptStats(PromptAgent.ClaudeCode).Sends == 2);
        Assert.Contains("BC-TEST sent while off", Texts(PromptAgent.ClaudeCode));
        Assert.DoesNotContain("BC-TEST sent while paused", Texts(PromptAgent.ClaudeCode));
    }

    [Fact]
    public async Task Restart_ReadsOnlyWhatWasAppended()
    {
        var path = Path.Combine(ClaudeRoot, "history.jsonl");
        AppendLines(path, ClaudeLine("BC-TEST a", 1_000, "s"), ClaudeLine("BC-TEST b", 2_000, "s"));
        await using (var first = new AgentPromptsIntegration(history, new ClaudeCodePromptSource(ClaudeRoot)) { LowPriority = false })
        {
            await first.SetEnabledAsync(true);
            await Wait.UntilAsync(() => store.GetStateValue(PromptArchiveState.ImportedStateName(PromptAgent.ClaudeCode)) is not null);
        }

        AppendLines(path, ClaudeLine("BC-TEST c", 3_000, "s"));
        await using var second = new AgentPromptsIntegration(history, new ClaudeCodePromptSource(ClaudeRoot)) { LowPriority = false };
        await second.SetEnabledAsync(true);
        await Wait.UntilAsync(() => store.GetPromptStats(PromptAgent.ClaudeCode).Sends == 3);
        await second.CatchUpAsync(Deadline);
    }

    [Fact]
    public void FileState_IdSurvivesAMove()
    {
        var path = Path.Combine(temp.Path, "a.jsonl");
        File.WriteAllText(path, "BC-TEST\n");
        string? before;
        using (var stream = PromptFileAccess.OpenShared(path))
        {
            var state = PromptFileAccess.StateOf(stream);
            Assert.Equal(8, state.Length);
            before = state.FileId;
            Assert.NotNull(before);
        }

        var moved = Path.Combine(temp.Path, "b.jsonl");
        File.Move(path, moved);
        using (var stream = PromptFileAccess.OpenShared(moved))
        {
            Assert.Equal(before, PromptFileAccess.StateOf(stream).FileId);
        }

        File.WriteAllText(path, "BC-TEST\n");
        using (var stream = PromptFileAccess.OpenShared(path))
        {
            Assert.NotEqual(before, PromptFileAccess.StateOf(stream).FileId);
        }
    }

    [Fact]
    public void ReadPaste_ByHashOnly()
    {
        Directory.CreateDirectory(Path.Combine(ClaudeRoot, "paste-cache"));
        File.WriteAllText(Path.Combine(ClaudeRoot, "paste-cache", "00000000aaaaaaaa.txt"), "BC-TEST paste ✓");
        Assert.Equal("BC-TEST paste ✓", PromptFileAccess.ReadPaste(ClaudeRoot, "00000000aaaaaaaa"));
        Assert.Null(PromptFileAccess.ReadPaste(ClaudeRoot, "00000000bbbbbbbb"));
        Assert.Null(PromptFileAccess.ReadPaste(ClaudeRoot, @"..\history"));
    }

    [Fact]
    public void Sources_FilesAndPaths()
    {
        var codex = new CodexPromptSource(CodexRoot);
        Assert.False(codex.HasData());
        var day = Directory.CreateDirectory(Path.Combine(CodexRoot, "sessions", "2026", "09", "30")).FullName;
        var archived = Directory.CreateDirectory(Path.Combine(CodexRoot, "archived_sessions")).FullName;
        File.WriteAllText(Path.Combine(day, "rollout-2026-09-30T07-00-00-a.jsonl"), string.Empty);
        File.WriteAllText(Path.Combine(day, "rollout-2026-09-30T07-00-00-a.jsonl.zst"), string.Empty);
        File.WriteAllText(Path.Combine(archived, "rollout-2026-08-01T07-00-00-b.jsonl.zst"), string.Empty);
        File.WriteAllText(Path.Combine(day, "notes.txt"), string.Empty);
        Assert.True(codex.HasData());

        var files = codex.EnumerateFiles().ToList();
        Assert.Equal(["rollout-2026-08-01T07-00-00-b.jsonl", "rollout-2026-09-30T07-00-00-a.jsonl"], files.Select(f => f.Key));
        Assert.False(files[1].Compressed);
        Assert.True(files[0].Compressed);
        Assert.NotNull(codex.Classify(Path.Combine(day, "rollout-2026-09-30T07-00-00-c.jsonl")));
        Assert.Null(codex.Classify(Path.Combine(day, "notes.txt")));
        Assert.Null(codex.Classify(Path.Combine(archived, "deeper", "rollout-x.jsonl")));

        var claude = new ClaudeCodePromptSource(ClaudeRoot);
        Assert.False(claude.HasData());
        File.WriteAllText(Path.Combine(ClaudeRoot, "history.jsonl"), string.Empty);
        Assert.Equal(PromptSourceKind.ClaudeHistory, Assert.Single(claude.EnumerateFiles()).Kind);
        Assert.NotNull(claude.Classify(Path.Combine(ClaudeRoot, "HISTORY.jsonl")));
        Assert.Null(claude.Classify(Path.Combine(ClaudeRoot, "projects", "history.jsonl")));
    }

    private List<string> Texts(PromptAgent agent) =>
        [.. store.QueryPrompts(new PromptQuery { Agent = agent, Limit = 1000 }, includeText: true, CancellationToken.None).Select(p => p.Text!)];

    private static void AppendLines(string path, params string[] lines)
    {
        using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        Write(stream, lines);
    }

    private static void Write(FileStream stream, params string[] lines)
    {
        stream.Write(Encoding.UTF8.GetBytes(string.Concat(lines.Select(l => l + "\n"))));
        stream.Flush();
    }

    private static string ClaudeLine(string display, long timestamp, string session, string pastes = "{}") =>
        $$"""{"display":"{{display}}","pastedContents":{{pastes}},"timestamp":{{timestamp}},"project":"K:\\BC-TEST","sessionId":"{{session}}"}""";

    private static string RolloutName(string id) => $"rollout-2026-09-30T07-00-00-{id}.jsonl";

    private static string Meta(string id, string source, string? threadSource, DateTimeOffset at)
    {
        var threadSourceJson = threadSource is null ? string.Empty : $",\"thread_source\":\"{threadSource}\"";
        return $$$"""{"timestamp":"{{{Iso(at)}}}","type":"session_meta","payload":{"id":"{{{id}}}","timestamp":"{{{Iso(at)}}}","cwd":"K:\\BC-TEST","originator":"Codex Desktop","source":{{{source}}}{{{threadSourceJson}}}}}""";
    }

    private static string UserMessage(string itemId, string text, DateTimeOffset at) =>
        $$$$"""{"timestamp":"{{{{Iso(at)}}}}","type":"event_msg","payload":{"type":"item_completed","item":{"type":"UserMessage","id":"{{{{itemId}}}}","content":[{"type":"text","text":"{{{{text}}}}","text_elements":[]}]}}}""";

    private static string Iso(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", System.Globalization.CultureInfo.InvariantCulture);
}
