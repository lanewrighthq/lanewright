using Engine.Integration.Tests.Infrastructure;
using Engine.Runtime;

namespace Engine.Integration.Tests.Runtime;

public class PollingLoopTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Runs the loop over the scripted rounds ('f' fails, 'w' finds no more work, 'm' finds more) and returns the
    // waits it took, in order.
    private static async Task<IReadOnlyList<double>> WaitsAsync(string rounds, TimeSpan interval, Action<RecordingTimeProvider, int>? during = null)
    {
        var time = new RecordingTimeProvider();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var index = 0;
        var failures = 0;
        await PollingLoop.RunAsync(
            _ =>
            {
                if (index == rounds.Length)
                {
                    stop.Cancel();
                    throw new OperationCanceledException(stop.Token);
                }

                during?.Invoke(time, index);
                var round = rounds[index++];
                return round == 'f' ? throw new InvalidOperationException("boom") : Task.FromResult(round == 'm');
            },
            interval,
            time,
            _ => failures++,
            stop.Token).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(rounds.Count(round => round == 'f'), failures);
        return time.Waits;
    }

    [Fact]
    public async Task Consecutive_failures_wait_longer_up_to_a_minute_and_a_success_resets_it() => Assert.Equal(
        [1, 2, 4, 8, 16, 32, 60, 60, 1, 1, 2],
        await WaitsAsync("ffffffffwff", TimeSpan.FromSeconds(1)));

    [Fact]
    public async Task More_waiting_work_runs_the_next_round_at_once() => Assert.Equal(
        [1, 1],
        await WaitsAsync("mmwf", TimeSpan.FromSeconds(1)));

    // The wait after a failure is never more than a minute, also for a loop that otherwise waits an hour.
    [Fact]
    public async Task A_long_interval_is_not_kept_after_a_failure() => Assert.Equal(
        [60, 60, 3600],
        await WaitsAsync("ffw", TimeSpan.FromHours(1)));

    // A round that ran for a long time before it failed (the job worker's whole run) starts the count anew.
    [Fact]
    public async Task A_failure_after_a_long_round_is_not_consecutive() => Assert.Equal(
        [1, 2, 1, 2],
        await WaitsAsync(
            "ffff",
            TimeSpan.FromSeconds(1),
            (time, round) =>
            {
                if (round == 2)
                {
                    time.Elapse(TimeSpan.FromMinutes(5));
                }
            }));
}
