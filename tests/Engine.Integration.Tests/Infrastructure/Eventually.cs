using System.Diagnostics;

namespace Engine.Integration.Tests.Infrastructure;

/// <summary>For the tests that watch a background loop run in real time.</summary>
public static class Eventually
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(50);

    /// <summary>Polls the condition until it holds; fails the test when it does not within the timeout.</summary>
    public static async Task AssertAsync(Func<Task<bool>> condition, TimeSpan? timeout = null)
    {
        var limit = timeout ?? DefaultTimeout;
        var elapsed = Stopwatch.StartNew();
        while (!await condition())
        {
            if (elapsed.Elapsed >= limit)
            {
                Assert.Fail($"The condition did not hold within {limit.TotalSeconds:0.#} seconds.");
            }

            await Task.Delay(PollInterval, TestContext.Current.CancellationToken);
        }
    }
}
