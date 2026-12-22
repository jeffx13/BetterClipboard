namespace BetterClipboard;

/// <summary>Waits for something that happens in the background. Both test projects use it.</summary>
internal static class Wait
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    public static Task UntilAsync(Func<bool> condition) => UntilAsync(() => Task.FromResult(condition()));

    public static async Task UntilAsync(Func<Task<bool>> condition)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, $"Nothing happened within {Limit.TotalSeconds:0} s.");
            await Task.Delay(20, TestContext.Current.CancellationToken);
        }
    }
}
