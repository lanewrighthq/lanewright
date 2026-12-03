using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Integration.Tests.Infrastructure;
using Engine.Runtime.Commands;
using Engine.Runtime.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Engine.Integration.Tests.Runtime;

public class JobExecutorTests(PostgresFixture fixture)
{
    private static readonly DateTimeOffset T0 = RuntimeHarness.StartTime;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Func<ServiceTaskContext, CancellationToken, Task<JsonObject?>> Throws(string message) =>
        (_, _) => throw new InvalidOperationException(message);

    private static Func<ServiceTaskContext, CancellationToken, Task<JsonObject?>> Returns(JsonObject? result) =>
        (_, _) => Task.FromResult(result);

    private async Task<(RuntimeHarness H, Guid Id)> StartServiceAsync(
        int retries = 3, string type = RuntimeHarness.HandlerType, Action<IServiceCollection>? configure = null)
    {
        var h = await RuntimeHarness.CreateAsync(fixture, configure);
        await h.DeployAsync(Processes.ServiceThenTask(retries, type));
        return (h, await h.StartAsync(vars: new() { ["to"] = "ali" }));
    }

    [Fact]
    public async Task Service_job_runs_the_handler_and_completes_the_task()
    {
        var (h, id) = await StartServiceAsync();
        await using var _ = h;
        h.Handler.Behavior = Returns(new() { ["sent"] = true });
        var job = Assert.Single(await h.JobsAsync(id));

        Assert.Equal(1, await h.Jobs.RunOnceAsync(Ct));

        var call = Assert.Single(h.Handler.Calls);
        Assert.Equal(
            (job.Id, id, "svc", RuntimeHarness.HandlerType, 1, RuntimeHarness.Tenant),
            (call.JobId, call.InstanceId, call.ElementId, call.HandlerType, call.Attempt, call.TenantId));
        Assert.Equal("ali", call.Variables["to"]!.GetValue<string>());
        Assert.Empty(await h.JobsAsync(id));
        Assert.Equal(["after"], (await h.TasksAsync(id)).Select(t => t.ElementId));
        Assert.True((await h.StateAsync(id))!.Variables["sent"]!.GetValue<bool>());
    }

    [Fact]
    public async Task Handler_gets_a_copy_of_the_variables()
    {
        var (h, id) = await StartServiceAsync();
        await using var _ = h;
        h.Handler.Behavior = (context, _) =>
        {
            context.Variables["to"] = "changed in place";
            throw new InvalidOperationException("after changing its input");
        };

        await h.Jobs.RunOnceAsync(Ct);

        Assert.Equal("ali", (await h.StateAsync(id))!.Variables["to"]!.GetValue<string>());
    }

    [Fact]
    public async Task Handler_failure_consumes_a_retry_and_backs_off()
    {
        var (h, id) = await StartServiceAsync();
        await using var _ = h;
        h.Handler.Behavior = Throws("smtp down");

        Assert.Equal(1, await h.Jobs.RunOnceAsync(Ct));

        var job = Assert.Single(await h.JobsAsync(id));
        Assert.Equal((2, 1, T0.AddSeconds(10), null), (job.Retries, job.Attempts, job.DueAt, job.LockedBy));
        Assert.Empty(await h.IncidentsAsync(id));
        Assert.Equal(0, await h.Jobs.RunOnceAsync(Ct));

        await h.AdvanceAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([1, 2], h.Handler.Calls.Select(call => call.Attempt));
        job = Assert.Single(await h.JobsAsync(id));
        Assert.Equal((1, 2, T0.AddSeconds(30)), (job.Retries, job.Attempts, job.DueAt));
    }

    [Fact]
    public async Task Last_failure_raises_a_JobFailed_incident()
    {
        var (h, id) = await StartServiceAsync(retries: 2);
        await using var _ = h;
        h.Handler.Behavior = Throws("smtp down");
        var job = Assert.Single(await h.JobsAsync(id));

        await h.Jobs.RunOnceAsync(Ct);
        await h.AdvanceAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, h.Handler.Calls.Count);
        Assert.Empty(await h.JobsAsync(id));
        var incident = Assert.Single(await h.IncidentsAsync(id));
        Assert.Equal(("JobFailed", "svc", job.Id), (incident.Code, incident.ElementId, incident.JobId));
        Assert.Contains("smtp down", incident.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_handler_is_a_failed_attempt()
    {
        var (h, id) = await StartServiceAsync(retries: 1, type: "nope");
        await using var _ = h;

        await h.Jobs.RunOnceAsync(Ct);

        var incident = Assert.Single(await h.IncidentsAsync(id));
        Assert.Contains("No handler is registered for 'nope'.", incident.Message, StringComparison.Ordinal);
        Assert.Empty(h.Handler.Calls);
    }

    [Fact]
    public async Task Handler_timeout_is_a_failed_attempt()
    {
        var (h, id) = await StartServiceAsync();
        await using var _ = h;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Handler.Behavior = async (_, ct) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return null;
        };

        var run = h.Jobs.RunOnceAsync(Ct);
        await entered.Task.WaitAsync(Ct);
        h.Time.Advance(TimeSpan.FromSeconds(30));
        await run;

        var job = Assert.Single(await h.JobsAsync(id));
        Assert.Equal((2, 1), (job.Retries, job.Attempts));
        Assert.Equal(1, await h.VersionAsync(id));
    }

    [Fact]
    public async Task Handler_result_that_is_not_json_counts_as_failed_attempt()
    {
        var (h, id) = await StartServiceAsync();
        await using var _ = h;
        h.Handler.Behavior = Returns(new() { ["x"] = JsonValue.Create(double.NaN) });

        await h.Jobs.RunOnceAsync(Ct);

        Assert.Equal(2, Assert.Single(await h.JobsAsync(id)).Retries);
        Assert.Equal(1, await h.VersionAsync(id));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(1)]
    public async Task Handler_result_with_nul_character_counts_as_failed_attempt(int retries)
    {
        var (h, id) = await StartServiceAsync(retries);
        await using var _ = h;
        h.Handler.Behavior = Returns(new() { ["x"] = "a\0b" });

        await h.Jobs.RunOnceAsync(Ct);

        if (retries > 1)
        {
            var job = Assert.Single(await h.JobsAsync(id));
            Assert.Equal((2, 1), (job.Retries, job.Attempts));
            Assert.Equal(1, await h.VersionAsync(id));
        }
        else
        {
            Assert.Empty(await h.JobsAsync(id));
            Assert.Equal("JobFailed", Assert.Single(await h.IncidentsAsync(id)).Code);
        }
    }

    [Fact]
    public async Task Failure_message_with_nul_is_sanitized()
    {
        var (h, id) = await StartServiceAsync(retries: 1);
        await using var _ = h;
        h.Handler.Behavior = Throws("a\0b");

        await h.Jobs.RunOnceAsync(Ct);

        Assert.Contains("a�b", Assert.Single(await h.IncidentsAsync(id)).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(1)]
    public async Task Oversized_handler_result_counts_as_failed_attempt(int retries)
    {
        var (h, id) = await StartServiceAsync(
            retries, configure: services => services.Configure<CommandProcessorOptions>(options => options.MaxStateBytes = 4096));
        await using var _ = h;
        h.Handler.Behavior = Returns(new() { ["big"] = new string('x', 5000) });

        await h.Jobs.RunOnceAsync(Ct);

        if (retries > 1)
        {
            Assert.Equal(2, Assert.Single(await h.JobsAsync(id)).Retries);
        }
        else
        {
            Assert.Equal("JobFailed", Assert.Single(await h.IncidentsAsync(id)).Code);
        }
    }

    [Fact]
    public async Task Timer_job_fires_when_due()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.Timer);
        var id = await h.StartAsync();

        await h.AdvanceAsync(TimeSpan.FromMinutes(4));
        Assert.Equal(InstanceStatus.Active, (await h.FindAsync(id))!.Status);
        Assert.Single(await h.JobsAsync(id));

        await h.AdvanceAsync(TimeSpan.FromMinutes(1));
        Assert.Equal(InstanceStatus.Completed, (await h.FindAsync(id))!.Status);
        Assert.Empty(await h.JobsAsync(id));
    }

    [Fact]
    public async Task Job_nobody_waits_for_is_deleted_without_running_the_handler()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.TwoTasks);
        var id = await h.StartAsync();
        await h.ScalarAsync<int>(
            """
            INSERT INTO job (tenant_id, id, kind, instance_id, element_id, handler_type, due_at, retries)
            VALUES (@Tenant, @jobId, 'Service', @id, 'svc', @HandlerType, @T0, 3) RETURNING 1
            """,
            new { RuntimeHarness.Tenant, jobId = Guid.NewGuid(), id, RuntimeHarness.HandlerType, T0 });

        Assert.Equal(1, await h.Jobs.RunOnceAsync(Ct));

        Assert.Empty(h.Handler.Calls);
        Assert.Empty(await h.JobsAsync(id));
        Assert.Equal(1, await h.VersionAsync(id));
    }

    [Fact]
    public async Task Late_completion_after_lease_expiry_is_a_noop()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.ServiceThenTask());
        var id = await h.StartAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Handler.Behavior = async (_, _) =>
        {
            if (h.Handler.Calls.Count == 1)
            {
                entered.SetResult();
                await release.Task;                               // only the first call is held
            }

            return null;
        };

        var slow = h.Jobs.RunOnceAsync(Ct);                      // worker A waits in the handler
        await entered.Task.WaitAsync(Ct);
        // A's lease runs out. The clock stays (the 30 s handler timeout must not fire); the lease ends by SQL.
        await h.ScalarAsync<int>("UPDATE job SET locked_until = @at RETURNING 1", new { at = h.Time.GetUtcNow() });
        Assert.Equal(1, await h.NewExecutor("b").RunOnceAsync(Ct));   // worker B takes the same job and completes it
        release.SetResult();
        await slow;                                               // A's late completion: no exception

        Assert.Equal(2, h.Handler.Calls.Count);
        Assert.Single(h.Handler.Calls.Select(c => c.JobId).Distinct());
        Assert.Equal(["after"], (await h.TasksAsync(id)).Select(t => t.ElementId));   // one task, not a second one
        Assert.Equal(2, await h.VersionAsync(id));
        Assert.Empty(await h.JobsAsync(id));
    }

    [Fact]
    public async Task Late_failure_after_lease_expiry_leaves_the_new_lease_alone()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.ServiceThenTask());
        var id = await h.StartAsync();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Handler.Behavior = async (_, _) =>
        {
            entered.SetResult();
            await release.Task;
            throw new InvalidOperationException("late");
        };
        var slow = h.Jobs.RunOnceAsync(Ct);
        await entered.Task.WaitAsync(Ct);
        // Another worker holds the job now.
        await h.ScalarAsync<int>("UPDATE job SET locked_by = 'b', locked_until = @at RETURNING 1", new { at = T0.AddMinutes(5) });

        release.SetResult();
        await slow;

        var job = Assert.Single(await h.JobsAsync(id));
        Assert.Equal((3, 0, "b"), (job.Retries, job.Attempts, job.LockedBy));
    }

    [Fact]
    public async Task Engine_failure_backs_off_without_consuming_retries()
    {
        var (h, id) = await StartServiceAsync();
        await using var _ = h;
        h.Store.BeforeCommit = _ =>
        {
            h.Store.BeforeCommit = null;
            throw new InvalidOperationException("database gone");
        };

        Assert.Equal(1, await h.Jobs.RunOnceAsync(Ct));

        var job = Assert.Single(await h.JobsAsync(id));
        Assert.Equal((3, 1, T0.AddSeconds(10), null), (job.Retries, job.Attempts, job.DueAt, job.LockedBy));
        Assert.Empty(await h.IncidentsAsync(id));

        await h.AdvanceAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(["after"], (await h.TasksAsync(id)).Select(t => t.ElementId));
        Assert.Equal(2, h.Handler.Calls.Count);
        Assert.Single(h.Handler.Calls.Select(c => c.JobId).Distinct());
    }

    [Fact]
    public async Task Engine_failure_of_a_timer_backs_off_too()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.Timer);
        var id = await h.StartAsync();
        h.Store.BeforeCommit = _ =>
        {
            h.Store.BeforeCommit = null;
            throw new InvalidOperationException("database gone");
        };

        await h.AdvanceAsync(TimeSpan.FromMinutes(5));

        var job = Assert.Single(await h.JobsAsync(id));
        Assert.Equal((0, 1, T0.AddMinutes(5).AddSeconds(10)), (job.Retries, job.Attempts, job.DueAt));
        await h.AdvanceAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(InstanceStatus.Completed, (await h.FindAsync(id))!.Status);
    }

    [Fact]
    public async Task Failing_fallback_reschedule_is_logged_and_the_job_waits_for_its_lease()
    {
        var (h, id) = await StartServiceAsync();
        await using var _ = h;
        h.Store.BeforeCommit = async _ =>
        {
            h.Store.BeforeCommit = null;
            // The reschedule after this failure fails as well: the job is not where the lease says.
            await h.ScalarAsync<int>("ALTER TABLE job ADD CONSTRAINT boom CHECK (attempts = 0) NOT VALID");
            throw new InvalidOperationException("database gone");
        };

        Assert.Equal(1, await h.Jobs.RunOnceAsync(Ct));

        var job = Assert.Single(await h.JobsAsync(id));
        Assert.Equal((3, 0, h.Jobs.WorkerId), (job.Retries, job.Attempts, job.LockedBy));
        await h.ScalarAsync<int>("ALTER TABLE job DROP CONSTRAINT boom");
        await h.AdvanceAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(["after"], (await h.TasksAsync(id)).Select(t => t.ElementId));
    }

    [Fact]
    public async Task Shutdown_gives_the_lease_back()
    {
        var (h, id) = await StartServiceAsync();
        await using var _ = h;
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        h.Handler.Behavior = async (_, ct) =>
        {
            await shutdown.CancelAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return null;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Jobs.RunOnceAsync(shutdown.Token));

        // M4: no attempt counted, and free to be taken at once instead of after the lease.
        var job = Assert.Single(await h.JobsAsync(id));
        Assert.Equal((3, 0, h.Jobs.WorkerId, (DateTimeOffset?)T0), (job.Retries, job.Attempts, job.LockedBy, job.LockedUntil));
        Assert.Empty(await h.IncidentsAsync(id));
        h.Handler.Behavior = (_, _) => Task.FromResult<JsonObject?>(null);
        Assert.Equal(1, await h.NewExecutor("next").RunOnceAsync(Ct));
        Assert.Equal(["after"], (await h.TasksAsync(id)).Select(t => t.ElementId));
    }

    // N1: a handler still running past the shutdown grace keeps its lease, so that no second worker runs the job
    // beside it; the lease runs out on its own.
    [Fact]
    public async Task Shutdown_keeps_the_lease_of_a_handler_still_running_past_the_grace()
    {
        var (h, id) = await StartServiceAsync();
        await using var _ = h;
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stalled = new TaskCompletionSource<JsonObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Handler.Behavior = async (_, _) =>
        {
            await shutdown.CancelAsync();
            entered.SetResult();
            return await stalled.Task;                             // still unwinding after its token is cancelled
        };

        var run = h.Jobs.RunOnceAsync(shutdown.Token);
        await entered.Task.WaitAsync(Ct);
        while (!run.IsCompleted)
        {
            h.Time.Advance(new JobExecutorOptions().ShutdownGrace);
            await Task.Delay(10, Ct);
        }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        var job = Assert.Single(await h.JobsAsync(id));
        Assert.Equal((3, 0, h.Jobs.WorkerId, (DateTimeOffset?)T0 + TimeSpan.FromSeconds(60)), (job.Retries, job.Attempts, job.LockedBy, job.LockedUntil));
        Assert.Single(h.Logs.Named("JobHandlerAbandoned"));
        stalled.SetResult(null);
    }

    // M4: the jobs of a round that shutdown kept from starting are given back too.
    [Fact]
    public async Task Shutdown_gives_back_the_jobs_it_never_started()
    {
        await using var h = await RuntimeHarness.CreateAsync(
            fixture, services => services.Configure<JobExecutorOptions>(options => options.MaxConcurrency = 1));
        await h.DeployAsync(Processes.ServiceThenTask());
        await h.StartManyAsync(3);
        using var shutdown = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        h.Handler.Behavior = async (_, ct) =>
        {
            await shutdown.CancelAsync();
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return null;
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => h.Jobs.RunOnceAsync(shutdown.Token));

        Assert.Single(h.Handler.Calls);
        Assert.All(await h.JobsAsync(), job => Assert.Equal(((DateTimeOffset?)T0, 0), (job.LockedUntil, job.Attempts)));
        h.Handler.Behavior = (_, _) => Task.FromResult<JsonObject?>(null);
        Assert.Equal(3, await h.NewExecutor("next").RunOnceAsync(Ct).WaitAsync(TimeSpan.FromSeconds(30), Ct));
    }

    // M4 in the production loop: a lane stopped by shutdown gives back what it holds.
    [Fact]
    public async Task The_production_loop_gives_its_leases_back_on_shutdown()
    {
        await using var h = await RuntimeHarness.CreateAsync(
            fixture, services => services.Configure<JobExecutorOptions>(options => options.MaxConcurrency = 2), realTime: true);
        await h.DeployAsync(Processes.ServiceThenTask());
        await h.StartManyAsync(2);
        var entered = 0;
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Handler.Behavior = async (_, ct) =>
        {
            if (Interlocked.Increment(ref entered) == 2)
            {
                both.SetResult();
            }

            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            return null;
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = h.Jobs.RunAsync(stop.Token);
        await both.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        var now = DateTimeOffset.UtcNow;
        Assert.All(await h.JobsAsync(), job => Assert.True(job.LockedUntil <= now, $"{job.LockedUntil:O} is after {now:O}"));
    }

    [Fact]
    public async Task Concurrency_is_bounded_and_every_job_runs()
    {
        await using var h = await RuntimeHarness.CreateAsync(
            fixture, services => services.Configure<JobExecutorOptions>(options => options.MaxConcurrency = 2));
        await h.DeployAsync(Processes.ServiceThenTask());
        for (var i = 0; i < 6; i++)
        {
            await h.StartAsync();
        }

        // Every call waits at the gate until the test lets one through, so the calls overlap as far as the bound allows.
        var arrivals = System.Threading.Channels.Channel.CreateUnbounded<int>();
        using var gate = new SemaphoreSlim(0);
        var running = 0;
        var peak = 0;
        h.Handler.Behavior = async (_, _) =>
        {
            InterlockedMax(ref peak, Interlocked.Increment(ref running));
            await arrivals.Writer.WriteAsync(0, Ct);
            await gate.WaitAsync(Ct);
            Interlocked.Decrement(ref running);
            return null;
        };

        var round = h.Jobs.RunOnceAsync(Ct);
        // Two enter before any leaves; each one let through lets exactly one more in.
        await arrivals.Reader.ReadAsync(Ct);
        await arrivals.Reader.ReadAsync(Ct);
        for (var i = 2; i < 6; i++)
        {
            Assert.Equal(2, Volatile.Read(ref running));
            gate.Release();
            await arrivals.Reader.ReadAsync(Ct);
        }

        gate.Release(2);
        Assert.Equal(6, await round);

        Assert.Equal(2, peak);
        Assert.Equal(6, await h.ScalarAsync<long>("SELECT count(*) FROM user_task WHERE element_id = 'after'"));
    }

    [Fact]
    public async Task Handler_that_ignores_its_token_is_abandoned_at_the_timeout()
    {
        var (h, id) = await StartServiceAsync();
        await using var _ = h;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stuck = new TaskCompletionSource<JsonObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Handler.Behavior = (_, _) =>
        {
            entered.SetResult();
            return stuck.Task;                                     // never looks at its token
        };

        var run = h.Jobs.RunOnceAsync(Ct);
        await entered.Task.WaitAsync(Ct);
        h.Time.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(1, await run.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        var job = Assert.Single(await h.JobsAsync(id));
        Assert.Equal((2, 1), (job.Retries, job.Attempts));
        Assert.Single(h.Logs.Named("JobHandlerAbandoned"));

        // When it ends at last, its outcome is only logged.
        stuck.SetException(new InvalidOperationException("finally"));
        await Eventually.AssertAsync(() => Task.FromResult(h.Logs.Named("AbandonedHandlerEnded").Count == 1));
        Assert.IsType<InvalidOperationException>(h.Logs.Named("AbandonedHandlerEnded")[0].Exception);
        Assert.Equal(1, await h.VersionAsync(id));
    }

    [Fact]
    public async Task Handler_that_blocks_its_thread_is_abandoned_too()
    {
        var (h, id) = await StartServiceAsync();
        await using var _ = h;
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Handler.Behavior = (_, _) =>
        {
            entered.SetResult();
            release.Wait(TimeSpan.FromSeconds(30), CancellationToken.None);   // blocks before any await, deaf to its token
            return Task.FromResult<JsonObject?>(null);
        };

        var run = h.Jobs.RunOnceAsync(Ct);
        await entered.Task.WaitAsync(Ct);
        h.Time.Advance(TimeSpan.FromSeconds(30));

        Assert.Equal(1, await run.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Equal(2, Assert.Single(await h.JobsAsync(id)).Retries);
        release.Set();
    }

    [Fact]
    public async Task Handler_exception_is_logged_with_the_attempt()
    {
        var (h, _) = await StartServiceAsync();
        await using var __ = h;
        h.Handler.Behavior = Throws("smtp down");

        await h.Jobs.RunOnceAsync(Ct);

        var entry = Assert.Single(h.Logs.Named("JobAttemptFailed"));
        Assert.Equal("smtp down", Assert.IsType<InvalidOperationException>(entry.Exception).Message);
    }

    [Fact]
    public async Task Late_last_failure_after_lease_expiry_is_JobGone_and_the_new_lease_decides()
    {
        var (h, id) = await StartServiceAsync(retries: 1);
        await using var _ = h;
        var aEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseA = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseB = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Handler.Behavior = async (_, _) =>
        {
            if (h.Handler.Calls.Count == 1)
            {
                aEntered.SetResult();
                await releaseA.Task;
                throw new InvalidOperationException("A gave up");     // A's last attempt fails …
            }

            bEntered.SetResult();
            await releaseB.Task;
            return new JsonObject { ["by"] = "b" };                  // … while B, which holds the job now, succeeds
        };

        var a = h.Jobs.RunOnceAsync(Ct);
        await aEntered.Task.WaitAsync(Ct);
        await h.ScalarAsync<int>("UPDATE job SET locked_until = @at RETURNING 1", new { at = h.Time.GetUtcNow() });
        var b = h.NewExecutor("b").RunOnceAsync(Ct);
        await bEntered.Task.WaitAsync(Ct);

        releaseA.SetResult();
        await a;                                                    // A's FailJob: JobGone, nothing stored
        Assert.Empty(await h.IncidentsAsync(id));
        Assert.Equal(1, await h.VersionAsync(id));
        Assert.Single(h.Logs.Named("JobLeaseLost"));

        releaseB.SetResult();
        await b;

        Assert.Empty(await h.IncidentsAsync(id));
        Assert.Equal(["after"], (await h.TasksAsync(id)).Select(t => t.ElementId));
        Assert.Equal("b", (await h.StateAsync(id))!.Variables["by"]!.GetValue<string>());
        Assert.Empty(await h.JobsAsync(id));
    }

    [Fact]
    public async Task Slow_handler_does_not_delay_a_due_timer()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture, realTime: true);
        await h.DeployAsync(Processes.ServiceThenTask());
        await h.DeployAsync("""
            <startEvent id="s"/><sequenceFlow id="f1" sourceRef="s" targetRef="wait"/>
            <intermediateCatchEvent id="wait"><timerEventDefinition><timeDuration>PT1S</timeDuration></timerEventDefinition></intermediateCatchEvent>
            <sequenceFlow id="f2" sourceRef="wait" targetRef="e"/><endEvent id="e"/>
            """, "timer");
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Handler.Behavior = async (_, _) =>
        {
            held.TrySetResult();
            await release.Task;
            return null;
        };
        var service = ActivatorUtilities.CreateInstance<JobExecutorService>(h.Services);
        await service.StartAsync(Ct);
        var slow = await h.StartAsync();
        await held.Task.WaitAsync(Ct);

        var timer = await h.StartAsync("timer");

        // The timer fires while the handler still holds its slot.
        await Eventually.AssertAsync(async () => (await h.FindAsync(timer))!.Status == InstanceStatus.Completed);
        Assert.False(release.Task.IsCompleted);
        Assert.Equal(1, await h.VersionAsync(slow));
        release.SetResult();
        await Eventually.AssertAsync(async () => (await h.TasksAsync(slow)).Select(t => t.ElementId).SequenceEqual(["after"]));
        await service.StopAsync(Ct);
        service.Dispose();
    }

    // P17: every service slot is held by a handler that hangs, with more service jobs waiting; a due timer is still
    // taken at the next poll of its own lane.
    [Fact]
    public async Task Timers_fire_while_every_service_slot_is_held()
    {
        await using var h = await RuntimeHarness.CreateAsync(
            fixture,
            services => services.Configure<JobExecutorOptions>(options =>
            {
                options.MaxConcurrency = 2;
                options.PollInterval = TimeSpan.FromMilliseconds(200);
            }),
            realTime: true);
        await h.DeployAsync(Processes.ServiceThenTask());
        await h.DeployAsync(Processes.Timer, "timer");
        for (var i = 0; i < 4; i++)
        {
            await h.StartAsync();
        }

        var entered = 0;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bothHeld = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Handler.Behavior = async (_, _) =>
        {
            if (Interlocked.Increment(ref entered) == 2)
            {
                bothHeld.SetResult();
            }

            await release.Task;
            return null;
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = h.Jobs.RunAsync(stop.Token);
        await bothHeld.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        var timer = await h.StartAsync("timer");
        await h.ScalarAsync<int>("UPDATE job SET due_at = due_at - interval '1 hour' WHERE instance_id = @timer RETURNING 1", new { timer });
        var due = System.Diagnostics.Stopwatch.StartNew();
        await Eventually.AssertAsync(async () => (await h.FindAsync(timer))!.Status == InstanceStatus.Completed);

        // Within the poll interval of the timer lane, with a margin for the test's own polling.
        Assert.InRange(due.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(2));
        Assert.Equal(2, Volatile.Read(ref entered));
        Assert.False(release.Task.IsCompleted);
        release.SetResult();
        await Eventually.AssertAsync(async () => await h.ScalarAsync<long>("SELECT count(*) FROM user_task WHERE element_id = 'after'") == 4);
        await stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        await ConsistencyChecker.AssertAsync(h);
    }

    // Task 7 N1: the production loop keeps to its bound, and on shutdown it ends without waiting for handlers that
    // ignore their token.
    [Fact]
    public async Task The_production_loop_keeps_its_bound_and_stops_past_stuck_handlers()
    {
        await using var h = await RuntimeHarness.CreateAsync(
            fixture, services => services.Configure<JobExecutorOptions>(options => options.MaxConcurrency = 2), realTime: true);
        await h.DeployAsync(Processes.ServiceThenTask());
        for (var i = 0; i < 6; i++)
        {
            await h.StartAsync();
        }

        var running = 0;
        var peak = 0;
        var arrivals = System.Threading.Channels.Channel.CreateUnbounded<int>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Handler.Behavior = async (_, _) =>
        {
            InterlockedMax(ref peak, Interlocked.Increment(ref running));
            await arrivals.Writer.WriteAsync(0, Ct);
            await release.Task;                                       // deaf to its token
            Interlocked.Decrement(ref running);
            return null;
        };
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = h.Jobs.RunAsync(stop.Token);
        await arrivals.Reader.ReadAsync(Ct);
        await arrivals.Reader.ReadAsync(Ct);

        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Equal(2, peak);
        Assert.Equal(2, h.Handler.Calls.Count);
        release.SetResult();
    }

    [Theory]
    [InlineData(nameof(JobExecutorOptions.BatchSize))]
    [InlineData(nameof(JobExecutorOptions.MaxConcurrency))]
    [InlineData(nameof(JobExecutorOptions.TimerConcurrency))]
    [InlineData(nameof(JobExecutorOptions.ShutdownGrace) + " negative")]
    [InlineData(nameof(JobExecutorOptions.ShutdownGrace) + " too long")]
    [InlineData(nameof(JobExecutorOptions.PollInterval))]
    [InlineData(nameof(JobExecutorOptions.HandlerTimeout))]
    [InlineData(nameof(JobExecutorOptions.RetryBackoffBase))]
    [InlineData(nameof(JobExecutorOptions.RetryBackoffMax))]
    public void Every_option_is_checked(string option)
    {
        var options = new JobExecutorOptions();
        switch (option)
        {
            case nameof(JobExecutorOptions.BatchSize): options.BatchSize = 0; break;
            case nameof(JobExecutorOptions.MaxConcurrency): options.MaxConcurrency = 0; break;
            case nameof(JobExecutorOptions.TimerConcurrency): options.TimerConcurrency = 0; break;
            case nameof(JobExecutorOptions.ShutdownGrace) + " negative": options.ShutdownGrace = TimeSpan.FromTicks(-1); break;
            case nameof(JobExecutorOptions.ShutdownGrace) + " too long": options.ShutdownGrace = options.HandlerTimeout; break;
            case nameof(JobExecutorOptions.PollInterval): options.PollInterval = TimeSpan.Zero; break;
            case nameof(JobExecutorOptions.HandlerTimeout): options.HandlerTimeout = TimeSpan.Zero; break;
            case nameof(JobExecutorOptions.RetryBackoffBase): options.RetryBackoffBase = TimeSpan.Zero; break;
            default: options.RetryBackoffMax = TimeSpan.FromSeconds(1); break;
        }

        using var provider = OfflineProvider();

        var error = Assert.Throws<ArgumentException>(() => ActivatorUtilities.CreateInstance<JobExecutor>(provider, Options.Create(options)));
        Assert.Contains(option.Split(' ')[0], error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(nameof(CommandProcessorOptions.MaxStateBytes))]
    [InlineData(nameof(CommandProcessorOptions.MaxConflictRetries))]
    [InlineData(nameof(CommandProcessorOptions.ConflictBackoffBase))]
    [InlineData(nameof(CommandProcessorOptions.ConflictBackoffMax))]
    public void Every_command_processor_option_is_checked(string option)
    {
        var options = new CommandProcessorOptions();
        switch (option)
        {
            case nameof(CommandProcessorOptions.MaxStateBytes): options.MaxStateBytes = 0; break;
            case nameof(CommandProcessorOptions.MaxConflictRetries): options.MaxConflictRetries = -1; break;
            case nameof(CommandProcessorOptions.ConflictBackoffBase): options.ConflictBackoffBase = TimeSpan.FromTicks(-1); break;
            default: options.ConflictBackoffMax = TimeSpan.FromMilliseconds(1); break;
        }

        using var provider = OfflineProvider();

        var error = Assert.Throws<ArgumentException>(() => ActivatorUtilities.CreateInstance<CommandProcessor>(provider, Options.Create(options)));
        Assert.Contains(option, error.Message, StringComparison.Ordinal);
    }

    // The engine's services on a database that is never opened.
    private static ServiceProvider OfflineProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(Npgsql.NpgsqlDataSource.Create("Host=localhost"));
        Engine.Runtime.Hosting.EngineServiceCollectionExtensions.AddEngineRuntime(services);
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Handler_timeout_must_be_shorter_than_the_lease()
    {
        using var provider = OfflineProvider();
        var options = new JobExecutorOptions { LeaseDuration = TimeSpan.FromSeconds(30), HandlerTimeout = TimeSpan.FromSeconds(30) };

        Assert.Throws<ArgumentException>(() => ActivatorUtilities.CreateInstance<JobExecutor>(provider, Options.Create(options)));
    }

    [Fact]
    public async Task Service_loop_processes_jobs_until_stopped()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture, realTime: true);
        await h.DeployAsync(Processes.ServiceThenTask());
        var service = ActivatorUtilities.CreateInstance<JobExecutorService>(h.Services);
        await service.StartAsync(Ct);

        var id = await h.StartAsync();

        await Eventually.AssertAsync(async () => (await h.TasksAsync(id)).Select(t => t.ElementId).SequenceEqual(["after"]));
        await service.StopAsync(Ct);
        service.Dispose();
    }

    // A database that keeps failing is not asked many times a second, nor logged as often.
    [Fact]
    public async Task Failed_acquisitions_wait_longer_each_time()
    {
        var time = new RecordingTimeProvider();
        await using var h = await RuntimeHarness.CreateAsync(fixture, services => services.AddSingleton<TimeProvider>(time));
        await h.ScalarAsync<int>("ALTER TABLE job RENAME COLUMN locked_by TO locked_by_x; SELECT 1");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        var run = h.Jobs.RunAsync(stop.Token);
        // Each lane backs off on its own, at its own pace: wait until both have come to 16 s.
        await time.UntilAsync(waits => waits.Count(wait => wait == 16) == 2).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
        // Two series of 0.5, 1, 2, … seconds, interleaved.
        Assert.Equal([0.5, 0.5, 1, 1, 2, 2, 4, 4, 8, 8, 16, 16], time.Waits.Where(wait => wait <= 16).Order());
        Assert.True(h.Logs.Named("JobRoundFailed").Count >= 12);
    }

    [Fact]
    public async Task Service_loop_survives_a_failing_round()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture, realTime: true);
        await h.DeployAsync(Processes.ServiceThenTask());
        var service = ActivatorUtilities.CreateInstance<JobExecutorService>(h.Services);
        // A broken job table fails whole rounds; the loop keeps polling until it is repaired.
        await h.ScalarAsync<int>("ALTER TABLE job RENAME COLUMN locked_by TO locked_by_x");
        await service.StartAsync(Ct);
        var id = await h.StartAsync();
        await Eventually.AssertAsync(() => Task.FromResult(h.Logs.Named("JobRoundFailed").Count > 0));

        await h.ScalarAsync<int>("ALTER TABLE job RENAME COLUMN locked_by_x TO locked_by");

        await Eventually.AssertAsync(async () => (await h.TasksAsync(id)).Select(t => t.ElementId).SequenceEqual(["after"]));
        await service.StopAsync(Ct);
        service.Dispose();
    }

    private static void InterlockedMax(ref int target, int value)
    {
        for (var seen = Volatile.Read(ref target); value > seen; seen = Volatile.Read(ref target))
        {
            if (Interlocked.CompareExchange(ref target, value, seen) == seen)
            {
                return;
            }
        }
    }
}
