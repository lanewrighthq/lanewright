using Engine.LoadTests.Driving;
using Engine.LoadTests.Results;

namespace Engine.Integration.Tests.Load;

// Real time, with generous bounds: the driver is a clock, so these tests wait for it.
public sealed class DriverTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DriverSettings Window(TimeSpan duration, int maxInFlight, TimeSpan? warmUp = null, TimeSpan? drain = null) =>
        new(warmUp ?? TimeSpan.Zero, duration, TimeSpan.FromMilliseconds(250), maxInFlight, drain ?? TimeSpan.FromSeconds(10));

    [Fact]
    public void Schedule_is_exact()
    {
        Assert.Equal(4000, Schedule.DueCount(TimeSpan.FromSeconds(1), 4000));
        Assert.Equal(0, Schedule.DueCount(TimeSpan.Zero, 4000));
        Assert.Equal(0, Schedule.DueCount(TimeSpan.FromSeconds(-1), 50));
        foreach (var rate in new[] { 50d, 400d, 4000d })
        {
            foreach (var k in new long[] { 1, 2, 7, 1000, 9999 })
            {
                var due = Schedule.DueAt(k, rate);
                Assert.Equal(k / rate, due.TotalSeconds, precision: 6);
                Assert.Equal(k, Schedule.DueCount(due, rate));
            }
        }
    }

    [Fact]
    public async Task Latency_counts_from_the_due_time()
    {
        var calm = new ActionPlan("calm", ActionClass.Command, 50, async ct =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(100), ct);
            return ActionOutcome.Ok;
        });

        var stats = (await OpenLoopDriver.RunAsync([calm], Window(TimeSpan.FromSeconds(2), 1000), Ct)).Single();

        Assert.Equal(100, stats.Sent);
        Assert.InRange(stats.P50.TotalMilliseconds, 95, 200);

        // 50 calls a second against a service that does 20: the queue grows, and the wait is in the number, not hidden.
        using var gate = new SemaphoreSlim(1);
        var jammed = new ActionPlan("jammed", ActionClass.Command, 50, async ct =>
        {
            await gate.WaitAsync(ct);
            try
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50), ct);
            }
            finally
            {
                gate.Release();
            }

            return ActionOutcome.Ok;
        });

        var queued = (await OpenLoopDriver.RunAsync([jammed], Window(TimeSpan.FromSeconds(1), 1000), Ct)).Single();

        Assert.Equal(0, queued.Dropped);
        Assert.True(queued.P99 > TimeSpan.FromMilliseconds(800), $"p99 was {queued.P99}: the queueing delay must be in the latency.");
    }

    [Fact]
    public async Task A_generator_that_cannot_send_on_time_shows_its_delay_in_the_latency()
    {
        // The action blocks the pacing thread for 40 ms of every 20 ms: the calls are sent late, and the lateness is the latency's too.
        var blocking = new ActionPlan("blocking", ActionClass.Command, 50, _ =>
        {
            Thread.Sleep(40);
            return Task.FromResult(ActionOutcome.Ok);
        });

        var result = await OpenLoopDriver.RunWithLagAsync([blocking], Window(TimeSpan.FromSeconds(1), 1000), Ct);

        var stats = result.Actions.Single();
        Assert.True(result.SendLagP99 > TimeSpan.FromMilliseconds(500), $"The send lag p99 was {result.SendLagP99}.");
        Assert.True(stats.P99 > TimeSpan.FromMilliseconds(500), $"The latency p99 was {stats.P99}: it must include the time the call waited to be sent.");
        Assert.Contains(Validity.CheckDriver(result.Actions, generatorSendLagP99: result.SendLagP99), problem => problem.Contains("lagged", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_saturated_driver_makes_the_run_invalid()
    {
        var neverEnds = new ActionPlan("stuck", ActionClass.Command, 200, async ct =>
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return ActionOutcome.Ok;
        });

        var stats = await OpenLoopDriver.RunAsync(
            [neverEnds], Window(TimeSpan.FromSeconds(1), maxInFlight: 10, drain: TimeSpan.FromMilliseconds(200)), Ct);

        var only = stats.Single();
        Assert.Equal(10, only.Sent);
        Assert.True(only.Dropped > 150, $"Dropped was {only.Dropped}.");
        Assert.Equal(10, only.Failed);
        var problems = Validity.CheckDriver(stats);
        Assert.Contains(problems, problem => problem.Contains("dropped", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Warm_up_calls_are_sent_but_not_recorded()
    {
        var seen = 0;
        var plan = new ActionPlan("counted", ActionClass.Read, 100, _ =>
        {
            Interlocked.Increment(ref seen);
            return Task.FromResult(ActionOutcome.Ok);
        });

        var stats = (await OpenLoopDriver.RunAsync(
            [plan], Window(TimeSpan.FromSeconds(1), 1000, warmUp: TimeSpan.FromSeconds(1)), Ct)).Single();

        Assert.Equal(100, stats.Sent);
        Assert.Equal(100, stats.Ok);
        Assert.True(Volatile.Read(ref seen) >= 190, $"The action saw {seen} calls; the warm-up must be sent as well.");
        Assert.Equal(stats.Sent, stats.Ok + stats.Refused + stats.Failed + stats.Starved + stats.Skipped + stats.Abandoned);
    }

    [Fact]
    public async Task Outcomes_are_counted_by_kind_and_the_timeline_has_points()
    {
        var calls = 0;
        var plan = new ActionPlan("mixed", ActionClass.Command, 100, _ =>
        {
            var outcome = (Interlocked.Increment(ref calls) % 4) switch
            {
                0 => ActionOutcome.Refused,
                1 => ActionOutcome.Ok,
                2 => ActionOutcome.Starved,
                _ => ActionOutcome.Failed,
            };
            return Task.FromResult(outcome);
        });

        var stats = (await OpenLoopDriver.RunAsync([plan], Window(TimeSpan.FromSeconds(1), 1000), Ct)).Single();

        Assert.Equal(100, stats.Sent);
        Assert.Equal(25, stats.Ok);
        Assert.Equal(25, stats.Refused);
        Assert.Equal(25, stats.Starved);
        Assert.Equal(25, stats.Failed);
        Assert.InRange(stats.Timeline.Count, 3, 5);
        Assert.InRange(stats.Timeline.Sum(point => point.Sent), 1, stats.Sent);
    }

    [Fact]
    public async Task An_action_that_throws_is_a_failure_with_its_first_message_kept()
    {
        var plan = new ActionPlan("broken", ActionClass.Read, 50, _ => throw new InvalidOperationException("boom"));

        var stats = (await OpenLoopDriver.RunAsync([plan], Window(TimeSpan.FromMilliseconds(500), 100), Ct)).Single();

        Assert.Equal(stats.Sent, stats.Failed);
        Assert.Contains("boom", stats.FirstFault, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_self_check_of_a_no_op_is_far_below_its_limit_on_an_idle_run()
    {
        var p99 = await OpenLoopDriver.SelfCheckAsync(1000, Ct, TimeSpan.FromSeconds(1));

        Assert.True(p99 < TimeSpan.FromMilliseconds(50), $"The no-op p99 was {p99}.");
    }

    [Fact]
    public async Task The_generator_lag_is_one_number_over_every_call_of_every_plan()
    {
        var plans = new[]
        {
            new ActionPlan("fast", ActionClass.Read, 200, _ => Task.FromResult(ActionOutcome.Ok)),
            new ActionPlan("slow", ActionClass.Read, 2, _ => Task.FromResult(ActionOutcome.Ok)),
        };

        var result = await OpenLoopDriver.RunWithLagAsync(plans, Window(TimeSpan.FromSeconds(1), 1000), Ct);

        Assert.Equal(2, result.Actions.Count);
        Assert.True(result.SendLagP99 < TimeSpan.FromMilliseconds(50), $"The send lag p99 was {result.SendLagP99}.");
        Assert.True(result.SendLagP99 >= result.Actions.Min(action => action.SendLagP50));
    }

    [Fact]
    public async Task A_call_that_ignores_its_cancellation_is_abandoned_and_counted_once()
    {
        // The action never ends and does not look at its token: the run gives up on it after the drain, which is neither ok nor failed.
        var deaf = new ActionPlan("deaf", ActionClass.Read, 20, _ => new TaskCompletionSource<ActionOutcome>().Task);

        var stats = (await OpenLoopDriver.RunAsync([deaf], Window(TimeSpan.FromSeconds(1), 1000, drain: TimeSpan.FromMilliseconds(150)), Ct)).Single();

        Assert.Equal(20, stats.Sent);
        Assert.Equal(20, stats.Abandoned);
        Assert.Equal(stats.Sent, stats.Ok + stats.Refused + stats.Failed + stats.Starved + stats.Skipped + stats.Abandoned);
        Assert.Contains(Validity.CheckDriver([stats]), problem => problem.Contains("abandoned", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Plans_need_distinct_names_and_positive_rates()
    {
        var plan = new ActionPlan("same", ActionClass.Read, 10, _ => Task.FromResult(ActionOutcome.Ok));

        await Assert.ThrowsAsync<ArgumentException>(() => OpenLoopDriver.RunAsync([plan, plan], Window(TimeSpan.FromSeconds(1), 10), Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => OpenLoopDriver.RunAsync(
            [plan with { Name = "zero", RatePerSecond = 0 }], Window(TimeSpan.FromSeconds(1), 10), Ct));
    }
}
