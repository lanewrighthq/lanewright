using Engine.Core.Execution;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Instances;
using Engine.Persistence.Jobs;
using Engine.Runtime;
using Engine.Runtime.History;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Engine.Integration.Tests.Concurrency;

/// <summary>
/// A process that dies at the worst moment, on the fake clock (F6). "Dies" is a commit hook that throws (the work was
/// done, its commit never happened), or a job taken under a lease and never given back.
/// </summary>
public class CrashRecoveryTests(PostgresFixture fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    private static readonly DateTimeOffset T0 = RuntimeHarness.StartTime;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<RuntimeHarness> HarnessAsync(string body)
    {
        var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(body);
        return h;
    }

    private static Task<IReadOnlyList<AcquiredJob>> AcquireAsDeadWorkerAsync(RuntimeHarness h) =>
        h.Services.GetRequiredService<JobStore>().AcquireAsync("dead", h.Time.GetUtcNow(), TimeSpan.FromSeconds(60), 10, Ct);

    private static Task<long> OutboxRowsAsync(RuntimeHarness h) => h.ScalarAsync<long>("SELECT count(*) FROM outbox");

    [Fact]
    public async Task Worker_that_dies_holding_a_lease_is_replaced_after_the_lease()
    {
        await using var h = await HarnessAsync(Processes.ServiceThenTask());
        var id = await h.StartAsync();
        Assert.Single(await AcquireAsDeadWorkerAsync(h));

        Assert.Equal(0, await h.Jobs.RunOnceAsync(Ct));
        await h.AdvanceAsync(TimeSpan.FromSeconds(60));

        Assert.Single(h.Handler.Calls);
        Assert.Equal(["after"], (await h.TasksAsync(id)).Select(task => task.ElementId));
        await ConsistencyChecker.AssertAsync(h);
    }

    // F19: the crash comes on the last attempt, as its FailJob is stored. The attempt is run again, not lost and not
    // counted twice: exactly one incident.
    [Fact]
    public async Task Crash_between_handler_and_commit_reruns_the_handler_with_the_same_job_id()
    {
        await using var h = await HarnessAsync(Processes.ServiceThenTask(retries: 1));
        var id = await h.StartAsync();
        var jobId = Assert.Single(await h.JobsAsync(id)).Id;
        h.Handler.Behavior = (_, _) => throw new InvalidOperationException("smtp down");
        var crashed = false;
        h.Store.BeforeCommit = commit =>
        {
            if (!crashed && commit.Effects.OfType<IncidentRaised>().Any())
            {
                crashed = true;
                throw new InvalidOperationException("the process died before its commit");
            }

            return Task.FromResult<CommitOutcome?>(null);
        };

        await h.Jobs.RunOnceAsync(Ct);

        Assert.Single(h.Handler.Calls);
        Assert.Empty(await h.IncidentsAsync(id));
        var job = Assert.Single(await h.JobsAsync(id));
        Assert.Equal((jobId, 1, T0.AddSeconds(10)), (job.Id, job.Retries, job.DueAt));
        Assert.Equal(1, await h.VersionAsync(id));

        await h.AdvanceAsync(TimeSpan.FromSeconds(10));

        Assert.Equal([jobId, jobId], h.Handler.Calls.Select(call => call.JobId));
        var incident = Assert.Single(await h.IncidentsAsync(id));
        Assert.Equal(("JobFailed", (Guid?)jobId), (incident.Code, incident.JobId));
        Assert.Empty(await h.JobsAsync(id));
        await ConsistencyChecker.AssertAsync(h);
    }

    [Fact]
    public async Task Crash_before_commit_loses_nothing_and_writes_nothing()
    {
        await using var h = await HarnessAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        var outbox = await OutboxRowsAsync(h);
        h.Store.BeforeCommit = _ =>
        {
            h.Store.BeforeCommit = null;
            throw new InvalidOperationException("the process died before its commit");
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.CompleteTaskAsync(id, "t"));

        Assert.Equal(1, await h.VersionAsync(id));
        Assert.Single(await h.TasksAsync(id));
        Assert.Equal(outbox, await OutboxRowsAsync(h));
        Assert.Equal(CommandStatus.Applied, (await h.CompleteTaskAsync(id, "t")).Status);
        await ConsistencyChecker.AssertAsync(h);
    }

    // P10: the commit went through, but its caller saw an error (the connection broke during COMMIT). The retry runs
    // the command again on what is stored; with its key it is a duplicate, and nothing is written twice.
    [Fact]
    public async Task A_commit_that_went_through_but_reported_failure_is_not_applied_twice()
    {
        await using var h = await HarnessAsync(Processes.TwoTasks);
        var id = await h.StartAsync();
        var task = Assert.Single(await h.TasksAsync(id));
        var store = new PostgresInstanceStore(h.Db);
        h.Store.BeforeCommit = async commit =>
        {
            h.Store.BeforeCommit = null;
            Assert.Equal(CommitOutcome.Committed, await store.CommitAsync(commit, Ct));
            throw new NpgsqlException("connection lost during COMMIT");
        };

        await Assert.ThrowsAsync<NpgsqlException>(
            () => h.Engine.CompleteUserTaskAsync(Tenant, task.Id, null, "user", "k", Ct));
        var retried = await h.Engine.CompleteUserTaskAsync(Tenant, task.Id, null, "user", "k", Ct);

        Assert.Equal(new CommandResult(id, CommandStatus.Duplicate), retried);
        Assert.Equal(2, await h.VersionAsync(id));
        Assert.Equal(["t2"], (await h.TasksAsync(id)).Select(t => t.ElementId));
        await ConsistencyChecker.AssertAsync(h);
    }

    // The same for a job: its CompleteJob was stored, the worker saw an error. The worker gives the job back (an
    // engine failure), but the job is gone, so the handler does not run a second time (P10, P13).
    [Fact]
    public async Task A_job_whose_commit_went_through_but_reported_failure_does_not_run_again()
    {
        await using var h = await HarnessAsync(Processes.ServiceThenTask());
        var id = await h.StartAsync();
        var store = new PostgresInstanceStore(h.Db);
        h.Store.BeforeCommit = async commit =>
        {
            h.Store.BeforeCommit = null;
            Assert.Equal(CommitOutcome.Committed, await store.CommitAsync(commit, Ct));
            throw new NpgsqlException("connection lost during COMMIT");
        };

        await h.Jobs.RunOnceAsync(Ct);
        await h.AdvanceAsync(TimeSpan.FromMinutes(5));

        Assert.Single(h.Handler.Calls);
        Assert.Equal(["after"], (await h.TasksAsync(id)).Select(t => t.ElementId));
        Assert.Empty(await h.JobsAsync(id));
        Assert.Single(h.Logs.Named("JobEngineFailure"));
        Assert.Single(h.Logs.Named("JobLeaseLost"));
        await ConsistencyChecker.AssertAsync(h);
    }

    // P16: the batch fails from inside, after the DELETE and most of the COPY, for a reason that is no row's fault.
    [Fact]
    public async Task Dispatcher_crash_mid_batch_neither_loses_nor_duplicates_history()
    {
        await using var h = await HarnessAsync(Processes.UserTask);
        var ids = new List<Guid>();
        for (var i = 0; i < 20; i++)
        {
            ids.Add(await h.StartAsync(vars: new() { ["initiator"] = "ali" }));
        }

        await h.ScalarAsync<int>($$"""
            CREATE FUNCTION boom() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF NEW.instance_id = '{{ids[^1]}}' AND NEW.ordinal = 4 THEN RAISE EXCEPTION 'the dispatcher died'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER boom BEFORE INSERT ON history_event FOR EACH ROW EXECUTE FUNCTION boom();
            SELECT 1
            """);
        var dispatcher = h.Services.GetRequiredService<OutboxDispatcher>();

        var error = await Assert.ThrowsAsync<PostgresException>(() => dispatcher.DispatchOnceAsync(Ct));

        Assert.Equal(PostgresErrorCodes.RaiseException, error.SqlState);
        Assert.Equal(20, await h.ScalarAsync<long>("SELECT count(*) FROM outbox WHERE kind = 'history'"));
        Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM history_event"));

        await h.ScalarAsync<int>("DROP TRIGGER boom ON history_event; SELECT 1");
        Assert.Equal(100, (await h.DispatchAsync()).Events);
        Assert.Equal(100, await h.ScalarAsync<long>(
            "SELECT count(*) FROM (SELECT DISTINCT instance_id, instance_version, ordinal FROM history_event) d"));
        await ConsistencyChecker.AssertAsync(h);
    }

    // P15: a row the history refuses is set aside, the others are written; once the cause is fixed, putting the row
    // back replays it, and the history is whole.
    [Fact]
    public async Task A_refused_history_row_waits_aside_and_replays_after_the_fix()
    {
        await using var h = await HarnessAsync(Processes.UserTask);
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            ids.Add(await h.StartAsync(vars: new() { ["initiator"] = "ali" }));
        }

        await h.ScalarAsync<int>(
            $"ALTER TABLE history_event ADD CONSTRAINT boom CHECK (instance_id <> '{ids[1]}'); SELECT 1");

        var result = await h.DispatchAsync();
        Assert.Equal((3, 10, 1), (result.Rows, result.Events, result.SetAside));
        Assert.Equal("history_failed", await h.ScalarAsync<string>("SELECT kind FROM outbox"));

        await h.ScalarAsync<int>("ALTER TABLE history_event DROP CONSTRAINT boom; UPDATE outbox SET kind = 'history'; SELECT 1");
        await ConsistencyChecker.AssertAsync(h);
        Assert.Equal(5, (await h.HistoryAsync(ids[1])).Count);
    }

    [Fact]
    public async Task Timer_start_job_of_a_dead_worker_fires_once_later()
    {
        await using var h = await HarnessAsync(Processes.TimerStart("<timeCycle>R/PT1H</timeCycle>"));
        h.Time.Advance(TimeSpan.FromHours(1));
        Assert.Single(await AcquireAsDeadWorkerAsync(h));

        await h.RunJobsAsync();
        Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM process_instance"));

        await h.AdvanceAsync(TimeSpan.FromSeconds(60));

        Assert.Equal(1, await h.ScalarAsync<long>("SELECT count(*) FROM process_instance"));
        Assert.Equal(T0.AddHours(2), Assert.Single(await h.JobsAsync()).DueAt);
        await ConsistencyChecker.AssertAsync(h);
    }
}
