using System.IO.Pipes;
using System.Text;
using BetterClipboard.Core.Cli;
using BetterClipboard.Core.Model;
using BetterClipboard.Core.Services;
using BetterClipboard.Core.Settings;
using BetterClipboard.Core.Storage;
using BetterClipboard.Windows.Cli;
using BetterClipboard.Windows.Clipboard;

namespace BetterClipboard.Windows.Tests;

public sealed class CliPipeServerTests
{
    [Fact]
    public async Task RoundTrip()
    {
        await using var server = StartServer((request, _) => Task.FromResult(new CliResponse { Ok = true, Message = $"echo {request.Command} {request.Query}" }));
        var response = await Send(server, new CliRequest { Command = CliCommands.Search, Query = "שלום ✓" });
        Assert.True(response.Ok);
        Assert.Equal("echo search שלום ✓", response.Message);
    }

    [Fact]
    public async Task Answer_MayBeLargerThanARequest()
    {
        await using var server = StartServer((_, _) => Task.FromResult(new CliResponse { Ok = true, Message = new string('x', CliEndpoint.MaxMessageBytes) }));
        Assert.Equal(CliEndpoint.MaxMessageBytes, (await Send(server, new CliRequest { Command = CliCommands.Get })).Message!.Length);
    }

    [Fact]
    public async Task SecondServer_IsRefused()
    {
        await using var first = StartServer((_, _) => Task.FromResult(new CliResponse { Ok = true }));
        await using var second = new CliPipeServer(first.PipeName, (_, _) => Task.FromResult(new CliResponse { Ok = true }));
        Assert.ThrowsAny<Exception>(second.Start);
        Assert.True((await Send(first, new CliRequest { Command = CliCommands.Status })).Ok);
    }

    [Fact]
    public async Task SlowRequest_DoesNotBlockOthers()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = StartServer(async (request, cancellationToken) =>
        {
            if (request.Command == CliCommands.Wait)
            {
                await release.Task.WaitAsync(cancellationToken);
            }

            return new CliResponse { Ok = true, Message = request.Command };
        });

        var slow = Send(server, new CliRequest { Command = CliCommands.Wait });
        var quick = await Send(server, new CliRequest { Command = CliCommands.Status }).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(CliCommands.Status, quick.Message);
        Assert.False(slow.IsCompleted);
        release.SetResult();
        Assert.Equal(CliCommands.Wait, (await slow).Message);
    }

    [Fact]
    public async Task ClientHangUp_CancelsHandler()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var server = StartServer(async (_, cancellationToken) =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                cancelled.SetResult();
                throw;
            }

            return new CliResponse { Ok = true };
        });

        using var hangUp = new CancellationTokenSource();
        var send = CliClient.SendAsync(server.PipeName, new CliRequest { Command = CliCommands.Wait }, TimeSpan.FromSeconds(30), hangUp.Token);

        // The send cannot end before its request is handled, unless it failed: then its own exception tells more than a timeout.
        var first = await Task.WhenAny(started.Task, send).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        if (first == send)
        {
            await send;
            Assert.Fail("The send ended before its request reached the handler.");
        }

        await hangUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => send);
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
    }

    /// <summary>An administrator's default owner is BUILTIN\Administrators, as on CI, and CurrentUserOnly would refuse the app's own pipe.</summary>
    [Fact]
    public async Task Owner_IsTheUser_EvenWhenElevated()
    {
        await using var server = StartServer((_, _) => Task.FromResult(new CliResponse { Ok = true }));
        using var pipe = new NamedPipeClientStream(".", server.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(5000, TestContext.Current.CancellationToken);

        using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
        var owner = pipe.GetAccessControl().GetOwner(typeof(System.Security.Principal.SecurityIdentifier));
        Assert.Equal(identity.User, owner);
        CliClient.VerifyServerOwner(pipe); // must not throw, elevated or not
        TestContext.Current.TestOutputHelper?.WriteLine($"elevated token (default owner differs from user): {identity.Owner != identity.User}");
    }

    [Fact]
    public async Task MalformedRequest_IsAnswered()
    {
        await using var server = StartServer((_, _) => Task.FromResult(new CliResponse { Ok = true }));
        using (var pipe = new NamedPipeClientStream(".", server.PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await pipe.ConnectAsync(5000, TestContext.Current.CancellationToken);
            CliClient.VerifyServerOwner(pipe);
            await pipe.WriteAsync(Encoding.UTF8.GetBytes("{not json\n"), TestContext.Current.CancellationToken);
            var line = await CliWire.ReadLineAsync(pipe, 1 << 20, TestContext.Current.CancellationToken);
            var answer = CliJson.DeserializeResponse(line!);
            Assert.Equal(CliErrorCodes.BadRequest, answer.ErrorCode);
        }

        Assert.True((await Send(server, new CliRequest { Command = CliCommands.Status })).Ok);
    }

    /// <summary>A connection that starts late must be served as itself, not as the next one.</summary>
    [Fact]
    public async Task ManyConnections_AreAllServed()
    {
        int served = 0;
        await using var server = StartServer((request, _) =>
        {
            Interlocked.Increment(ref served);
            return Task.FromResult(new CliResponse { Ok = true, Message = request.Query });
        });

        async Task<string?> Ask(int i)
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            var response = await CliClient.SendAsync(server.PipeName, new CliRequest { Command = CliCommands.Search, Query = $"q{i}" }, TimeSpan.FromSeconds(30), deadline.Token);
            return response.Message;
        }

        for (int i = 0; i < 100; i++)
        {
            Assert.Equal($"q{i}", await Ask(i));
        }

        var parallel = await Task.WhenAll(Enumerable.Range(100, 24).Select(Ask));
        Assert.Equal(Enumerable.Range(100, 24).Select(i => $"q{i}"), parallel);
        Assert.Equal(124, served);
    }

    private static CliPipeServer StartServer(Func<CliRequest, CancellationToken, Task<CliResponse>> handler)
    {
        var server = new CliPipeServer($"BetterClipboard.Tests.{Guid.NewGuid():N}", handler);
        server.Start();
        return server;
    }

    private static Task<CliResponse> Send(CliPipeServer server, CliRequest request) =>
        CliClient.SendAsync(server.PipeName, request, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
}

[Collection(IsolatedClipboardCollection.Name)]
public sealed class CliEndToEndTests : IAsyncLifetime
{
    private readonly IsolatedClipboard isolation = new();
    private readonly TempDirectory temp = new();
    private ClipHistoryService history = null!;
    private ClipboardMonitor monitor = null!;
    private CliPipeServer server = null!;

    public ValueTask InitializeAsync()
    {
        var store = temp.OpenStore();
        history = new ClipHistoryService(store, null, () => new CaptureRules());
        history.Start();
        monitor = new ClipboardMonitor(() => new CaptureOptions(), new SourceAppResolver()) { IsolatedDesktop = isolation.Desktop };
        monitor.Captured += (_, capture) => history.AddAsync(capture);
        monitor.Start();
        var processor = new CliCommandProcessor(history, monitor, null, () => new AppSettings(), () => null, "test");
        server = new CliPipeServer($"BetterClipboard.Tests.{Guid.NewGuid():N}", processor.ExecuteAsync);
        server.Start();
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await server.DisposeAsync();
        monitor.Dispose();
        await history.DisposeAsync();
        isolation.Dispose();
        temp.Dispose();
    }

    [Fact]
    public async Task PutAndCopy_WriteTheClipboard()
    {
        using var producer = new ClipboardProducer(isolation);
        var put = await Send(new CliRequest { Command = CliCommands.Put, Text = "from bclip ✓" });
        Assert.True(put.Ok, put.Error);
        Assert.Equal("from bclip ✓", await producer.ReadTextAsync());

        await producer.WriteBurstAsync(["copied by another app"]);
        await Wait.UntilAsync(async () => (await history.GetStatsAsync()).Count == 2);

        var copy = await Send(new CliRequest { Command = CliCommands.Copy, Id = put.Item!.Id });
        Assert.True(copy.Ok, copy.Error);
        Assert.Equal("from bclip ✓", await producer.ReadTextAsync());

        // Our own writes were ignored by the monitor: still exactly two items.
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.Equal(2, (await history.GetStatsAsync()).Count);
    }

    [Fact]
    public async Task Wait_SeesTheNextCopy()
    {
        using var producer = new ClipboardProducer(isolation);
        var waiting = Send(new CliRequest { Command = CliCommands.Wait, TimeoutSeconds = 10 });
        await Task.Delay(200, TestContext.Current.CancellationToken);
        await producer.WriteBurstAsync(["the error message\nat line 42"]);
        var arrived = await waiting.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True(arrived.Ok, arrived.Error);
        Assert.Equal("the error message\nat line 42", arrived.Item!.Text);
    }

    [Fact]
    public async Task Forget_KeepsRealCopiesOut()
    {
        using var producer = new ClipboardProducer(isolation);
        await producer.WriteBurstAsync(["BC-TEST forgotten secret"]);
        await Wait.UntilAsync(async () => (await history.GetStatsAsync()).Count == 1);
        var id = (await Send(new CliRequest { Command = CliCommands.List })).Items!.Single().Id;
        var forget = await Send(new CliRequest { Command = CliCommands.Forget, Id = id });
        Assert.True(forget.Ok, forget.Error);
        Assert.Equal(0, (await history.GetStatsAsync()).Count);

        // Far more than the 2 ms in which every copy is read, so neither is overwritten.
        await producer.WriteBurstAsync(["BC-TEST forgotten secret\r\n", "BC-TEST allowed copy"], TimeSpan.FromMilliseconds(50));

        // Captures are stored in order, so once the allowed copy is in, the forgotten one was already handled.
        await Wait.UntilAsync(async () => (await history.GetStatsAsync()).Count == 1);
        Assert.Equal(["BC-TEST allowed copy"], (await Send(new CliRequest { Command = CliCommands.List })).Items!.Select(i => i.Preview));
        Assert.Equal(1, (await history.GetForgottenAsync()).Single().BlockedCount);
    }

    private Task<CliResponse> Send(CliRequest request) =>
        CliClient.SendAsync(server.PipeName, request, TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
}
