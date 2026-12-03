using System.Text.Json;
using Engine.Core.Tests.Harness;
using Engine.Core.Timers;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Definitions;
using Engine.Persistence.Instances;
using Engine.Persistence.Jobs;
using Engine.Runtime.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Engine.Integration.Tests.Runtime;

public class TimerStartTests(PostgresFixture fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    private static readonly DateTimeOffset T0 = RuntimeHarness.StartTime;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Cycle(string text) => Processes.TimerStart($"<timeCycle>{text}</timeCycle>");

    private async Task<(RuntimeHarness H, DeployedDefinition Definition)> DeployAsync(string body)
    {
        var h = await RuntimeHarness.CreateAsync(fixture);
        return (h, await h.DeployAsync(body));
    }

    private static Task<DeploymentResult> DeployResultAsync(RuntimeHarness h, string body, string tenant = Tenant) =>
        h.Engine.DeployAsync(tenant, BpmnXml.Wrap(body, "p"), Ct);

    private static Task<long> InstanceCountAsync(RuntimeHarness h) =>
        h.ScalarAsync<long>("SELECT count(*) FROM process_instance");

    private static Task<long> JobCountAsync(RuntimeHarness h, string where = "true") =>
        h.ScalarAsync<long>($"SELECT count(*) FROM job WHERE {where}");

    // Leases the one due job, as a worker would before firing it.
    private static async Task<AcquiredJob> AcquireAsync(RuntimeHarness h) =>
        Assert.Single(await h.Services.GetRequiredService<JobStore>()
            .AcquireAsync("w", h.Time.GetUtcNow(), TimeSpan.FromSeconds(60), 10, Ct));

    private static TimerStartRunner Runner(RuntimeHarness h) => h.Services.GetRequiredService<TimerStartRunner>();

    [Fact]
    public async Task Deploy_schedules_a_job_per_timer_start_event()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);

        var result = await DeployResultAsync(h, Cycle("R/PT1H"));

        Assert.Equal([new ScheduledTimerStart("ts", T0.AddHours(1))], result.TimerStarts);
        var job = Assert.Single(await h.JobsAsync());
        Assert.Equal(("TimerStart", result.Definition!.Id, "ts", T0.AddHours(1)), (job.Kind, job.DefinitionId, job.ElementId, job.DueAt));
        Assert.Null(job.InstanceId);
        Assert.Equal(0, job.Retries);
    }

    [Fact]
    public async Task Two_timer_start_events_get_a_job_each()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);

        var result = await DeployResultAsync(h, """
            <startEvent id="a"><timerEventDefinition><timeCycle>R/PT1H</timeCycle></timerEventDefinition></startEvent>
            <startEvent id="b"><timerEventDefinition><timeDuration>PT5M</timeDuration></timerEventDefinition></startEvent>
            <sequenceFlow id="fa" sourceRef="a" targetRef="t"/><sequenceFlow id="fb" sourceRef="b" targetRef="t"/>
            <userTask id="t"/><sequenceFlow id="fe" sourceRef="t" targetRef="e"/><endEvent id="e"/>
            """);

        Assert.Equal(
            [new ScheduledTimerStart("a", T0.AddHours(1)), new ScheduledTimerStart("b", T0.AddMinutes(5))],
            result.TimerStarts);
        Assert.Equal(["b", "a"], (await h.JobsAsync()).Select(job => job.ElementId));
        await h.AdvanceAsync(TimeSpan.FromMinutes(5));
        Assert.Equal(1, await InstanceCountAsync(h));
        Assert.Equal(["a"], (await h.JobsAsync()).Where(job => job.Kind == "TimerStart").Select(job => job.ElementId));
    }

    [Fact]
    public async Task Timer_start_fires_and_reschedules_on_the_grid()
    {
        var (h, definition) = await DeployAsync(Cycle("R/PT1H"));
        await using var _ = h;

        await h.AdvanceAsync(TimeSpan.FromMinutes(70));

        Assert.Equal(1, await InstanceCountAsync(h));
        Assert.Null(await h.ScalarAsync<string?>("SELECT business_key FROM process_instance"));
        var task = Assert.Single(await h.TasksAsync());
        Assert.Equal("t", task.ElementId);
        Assert.Equal(definition.Id, (await h.FindAsync(task.InstanceId))!.DefinitionId);
        var job = Assert.Single(await h.JobsAsync());
        // On the grid, not an hour after it fired.
        Assert.Equal(("TimerStart", definition.Id, "ts", T0.AddHours(2)), (job.Kind, job.DefinitionId, job.ElementId, job.DueAt));
        Assert.Null(job.LockedBy);
        Assert.Equal(0, job.Attempts);
    }

    [Fact]
    public async Task Missed_occurrences_coalesce_into_one_start()
    {
        var (h, _) = await DeployAsync(Cycle("R5/PT1H"));
        await using var __ = h;

        await h.AdvanceAsync(TimeSpan.FromMinutes(210));
        Assert.Equal(1, await InstanceCountAsync(h));
        Assert.Equal(T0.AddHours(4), Assert.Single(await h.JobsAsync()).DueAt);

        await h.AdvanceAsync(TimeSpan.FromMinutes(30));
        Assert.Equal(2, await InstanceCountAsync(h));
        Assert.Equal(T0.AddHours(5), Assert.Single(await h.JobsAsync()).DueAt);

        await h.AdvanceAsync(TimeSpan.FromHours(1));
        Assert.Equal(3, await InstanceCountAsync(h));
        Assert.Empty(await h.JobsAsync());
    }

    [Fact]
    public async Task One_off_duration_timer_start_fires_once()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);
        var result = await DeployResultAsync(h, Processes.TimerStart("<timeDuration>PT10M</timeDuration>"));
        Assert.Equal([new ScheduledTimerStart("ts", T0.AddMinutes(10))], result.TimerStarts);
        Assert.Equal(T0.AddMinutes(10), Assert.Single(await h.JobsAsync()).DueAt);
        Assert.Null(await h.ScalarAsync<string?>("SELECT payload::text FROM job"));

        await h.AdvanceAsync(TimeSpan.FromMinutes(10));

        Assert.Equal(1, await InstanceCountAsync(h));
        Assert.Empty(await h.JobsAsync());
    }

    [Fact]
    public async Task Future_date_timer_start_with_an_offset_is_scheduled_at_that_instant()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);

        var result = await DeployResultAsync(h, Processes.TimerStart("<timeDate>2026-12-01T09:00:00+03:00</timeDate>"));

        var instant = new DateTimeOffset(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);
        Assert.Equal(instant, Assert.Single(result.TimerStarts).DueAt);
        Assert.Equal(TimeSpan.Zero, result.TimerStarts[0].DueAt.Offset);
        Assert.Equal(instant, Assert.Single(await h.JobsAsync()).DueAt);
    }

    [Theory]
    [InlineData("<timeDate>2020-01-01T00:00:00Z</timeDate>")]
    [InlineData("<timeDate>2025-12-31T23:59:59.9999999Z</timeDate>")]
    [InlineData("<timeCycle>R2/2020-01-01T00:00:00Z/PT1H</timeCycle>")]
    public async Task Past_date_timer_start_is_not_scheduled(string timer)
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);

        var result = await DeployResultAsync(h, Processes.TimerStart(timer));

        Assert.True(result.Success);
        Assert.True(result.IsNewVersion);
        Assert.Empty(result.TimerStarts);
        Assert.Empty(await h.JobsAsync());
    }

    // Only a time before the deployment has passed (P14): due at that very instant is due now.
    [Theory]
    [InlineData("<timeDate>2026-01-01T00:00:00Z</timeDate>")]
    [InlineData("<timeDuration>PT0S</timeDuration>")]
    public async Task Timer_start_due_at_the_deploy_instant_is_scheduled_and_fires_once(string timer)
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);

        var result = await DeployResultAsync(h, Processes.TimerStart(timer));

        Assert.Equal([new ScheduledTimerStart("ts", T0)], result.TimerStarts);
        Assert.Equal(T0, Assert.Single(await h.JobsAsync()).DueAt);
        Assert.Equal(1, await h.RunJobsAsync());
        Assert.Equal(1, await InstanceCountAsync(h));
        Assert.Empty(await h.JobsAsync());
    }

    [Fact]
    public async Task Timer_start_that_cannot_be_computed_rejects_the_deploy()
    {
        await using var h = await RuntimeHarness.CreateAsync(fixture);

        var result = await DeployResultAsync(h, Cycle("R/9999-12-31T23:59:59Z/P1Y"));

        Assert.False(result.Success);
        Assert.False(result.IsNewVersion);
        var error = Assert.Single(result.Errors);
        Assert.Equal(("ts", "InvalidTimer"), (error.ElementId, error.Code));
        Assert.NotEmpty(error.Message);
        Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM process_definition"));
        Assert.Empty(await h.JobsAsync());
    }

    [Fact]
    public async Task A_rejected_new_version_keeps_the_old_schedule()
    {
        var (h, definition) = await DeployAsync(Cycle("R/PT1H"));
        await using var _ = h;

        var result = await DeployResultAsync(h, Cycle("R/9999-12-31T23:59:59Z/P1Y"));

        Assert.False(result.Success);
        Assert.Equal(definition.Id, Assert.Single(await h.JobsAsync()).DefinitionId);
    }

    [Fact]
    public async Task New_version_cancels_the_old_versions_timer_starts()
    {
        var (h, _) = await DeployAsync(Cycle("R/PT1H"));
        await using var __ = h;
        h.Time.Advance(TimeSpan.FromMinutes(30));

        var v2 = await h.DeployAsync(Cycle("R/PT2H"));

        var job = Assert.Single(await h.JobsAsync());
        Assert.Equal((v2.Id, T0.AddMinutes(150)), (job.DefinitionId, job.DueAt));
    }

    [Fact]
    public async Task New_version_without_a_timer_start_removes_the_job()
    {
        var (h, _) = await DeployAsync(Cycle("R/PT1H"));
        await using var __ = h;

        await h.DeployAsync(Processes.UserTask);

        Assert.Empty(await h.JobsAsync());
    }

    [Fact]
    public async Task A_new_version_leaves_other_processes_and_tenants_alone()
    {
        var (h, definition) = await DeployAsync(Cycle("R/PT1H"));
        await using var _ = h;
        await h.DeployAsync(Cycle("R/PT1H"), "q");
        await DeployResultAsync(h, Cycle("R/PT1H"), "t2");

        await DeployResultAsync(h, Processes.UserTask, "t2");
        await h.DeployAsync(Processes.UserTask, "q");

        Assert.Equal(
            [definition.Id],
            (await h.JobsAsync()).Select(job => job.DefinitionId!.Value));
        Assert.Equal(1, await JobCountAsync(h));
    }

    [Fact]
    public async Task Redeploying_the_same_xml_keeps_the_schedule()
    {
        var (h, _) = await DeployAsync(Cycle("R/PT1H"));
        await using var __ = h;
        var before = Assert.Single(await h.JobsAsync());
        h.Time.Advance(TimeSpan.FromMinutes(30));

        var again = await DeployResultAsync(h, Cycle("R/PT1H"));

        Assert.False(again.IsNewVersion);
        Assert.Empty(again.TimerStarts);
        var job = Assert.Single(await h.JobsAsync());
        Assert.Equal((before.Id, T0.AddHours(1)), (job.Id, job.DueAt));
    }

    [Fact]
    public async Task Redeploying_a_version_whose_timer_can_no_longer_be_computed_changes_nothing()
    {
        // The first run of this cycle is computable only before its start: later, the next one is past the calendar.
        var (h, definition) = await DeployAsync(Cycle("R/9998-12-31T00:00:00Z/P1Y"));
        await using var _ = h;
        h.Time.SetUtcNow(new DateTimeOffset(9999, 12, 31, 12, 0, 0, TimeSpan.Zero));

        var again = await DeployResultAsync(h, Cycle("R/9998-12-31T00:00:00Z/P1Y"));

        Assert.True(again.Success);
        Assert.False(again.IsNewVersion);
        Assert.Equal(definition.Id, again.Definition!.Id);
        Assert.Single(await h.JobsAsync());
    }

    [Fact]
    public async Task Two_workers_firing_the_same_timer_start_start_one_instance()
    {
        var (h, _) = await DeployAsync(Cycle("R/PT1H"));
        await using var __ = h;
        h.Time.Advance(TimeSpan.FromHours(1));
        var job = await AcquireAsync(h);

        var outcomes = await Task.WhenAll(
            Task.Run(() => Runner(h).FireAsync(job, Ct), Ct),
            Task.Run(() => Runner(h).FireAsync(job, Ct), Ct));

        Assert.Equal([CommitOutcome.Committed, CommitOutcome.JobGone], outcomes.Order());
        Assert.Equal(1, await InstanceCountAsync(h));
        Assert.Equal(1, await h.ScalarAsync<long>("SELECT count(*) FROM outbox"));
        var next = Assert.Single(await h.JobsAsync());
        Assert.Equal(T0.AddHours(2), next.DueAt);
    }

    [Fact]
    public async Task A_new_version_deployed_before_the_firing_commits_makes_it_JobGone()
    {
        var (h, _) = await DeployAsync(Cycle("R/PT1H"));
        await using var __ = h;
        h.Time.Advance(TimeSpan.FromHours(1));
        var job = await AcquireAsync(h);
        var v2 = await h.DeployAsync(Cycle("R/PT2H"));

        Assert.Equal(CommitOutcome.JobGone, await Runner(h).FireAsync(job, Ct));

        Assert.Equal(0, await InstanceCountAsync(h));
        Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM outbox"));
        Assert.Equal(v2.Id, Assert.Single(await h.JobsAsync()).DefinitionId);
    }

    // The other order: a firing is in its transaction, holding the shared lock with its next job inserted, when a
    // deployment comes. The deployment waits for it and then removes that new job too. It can only see that job if
    // it runs read committed; in a repeatable read transaction its snapshot would predate the wait.
    [Fact]
    public async Task Deploy_waits_for_a_firing_and_removes_the_job_it_inserted()
    {
        var (h, v1) = await DeployAsync(Cycle("R/PT1H"));
        await using var _ = h;

        await using var firing = await h.Db.OpenConnectionAsync(Ct);
        await using var transaction = await firing.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand(
            """
            SELECT pg_advisory_xact_lock_shared(hashtextextended('def:' || 't1' || chr(31) || 'p', 0));
            INSERT INTO job (tenant_id, id, kind, definition_id, element_id, due_at, retries)
            VALUES ('t1', gen_random_uuid(), 'TimerStart', @definitionId, 'ts', @dueAt, 0)
            """,
            firing,
            transaction))
        {
            command.Parameters.AddWithValue("definitionId", v1.Id);
            command.Parameters.AddWithValue("dueAt", T0.AddHours(1));
            await command.ExecuteNonQueryAsync(Ct);
        }

        var deploy = Task.Run(() => DeployResultAsync(h, Cycle("R/PT2H")), Ct);
        await Eventually.AssertAsync(async () =>
            await h.ScalarAsync<long>("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted") > 0);
        Assert.False(deploy.IsCompleted);
        await transaction.CommitAsync(Ct);
        var result = await deploy;

        var job = Assert.Single(await h.JobsAsync());
        Assert.Equal(result.Definition!.Id, job.DefinitionId);
    }

    // A deployment that holds the exclusive lock makes a firing wait: the firing really takes the shared one.
    [Fact]
    public async Task A_firing_waits_while_a_deployment_holds_the_lock()
    {
        var (h, _) = await DeployAsync(Cycle("R/PT1H"));
        await using var __ = h;
        h.Time.Advance(TimeSpan.FromHours(1));
        var job = await AcquireAsync(h);
        await using var deploying = await h.Db.OpenConnectionAsync(Ct);
        await using var transaction = await deploying.BeginTransactionAsync(Ct);
        await using (var command = new NpgsqlCommand(
            "SELECT pg_advisory_xact_lock(hashtextextended('def:' || 't1' || chr(31) || 'p', 0))", deploying, transaction))
        {
            await command.ExecuteNonQueryAsync(Ct);
        }

        var firing = Task.Run(() => Runner(h).FireAsync(job, Ct), Ct);
        await Eventually.AssertAsync(async () =>
            await h.ScalarAsync<long>("SELECT count(*) FROM pg_locks WHERE locktype = 'advisory' AND NOT granted") > 0);
        Assert.False(firing.IsCompleted);
        Assert.Equal(0, await InstanceCountAsync(h));

        await transaction.RollbackAsync(Ct);

        Assert.Equal(CommitOutcome.Committed, await firing);
        Assert.Equal(1, await InstanceCountAsync(h));
    }

    [Fact]
    public async Task Deploy_racing_with_a_firing_never_leaves_the_old_timer_running()
    {
        for (var round = 0; round < 20; round++)
        {
            var (h, v1) = await DeployAsync(Cycle("R/PT1H"));
            await using var _ = h;
            h.Time.Advance(TimeSpan.FromHours(1));
            var job = await AcquireAsync(h);

            var firing = Task.Run(() => Runner(h).FireAsync(job, Ct), Ct);
            var deploy = Task.Run(() => DeployResultAsync(h, Cycle("R/PT2H")), Ct);
            await Task.WhenAll(firing, deploy);

            Assert.True((await deploy).Success);
            Assert.Equal(0, await JobCountAsync(h, $"definition_id = '{v1.Id}'"));
            Assert.Equal(1, await JobCountAsync(h, "kind = 'TimerStart'"));
            Assert.Equal(1, await JobCountAsync(h, $"definition_id = '{(await deploy).Definition!.Id}'"));
            Assert.Equal((await firing) == CommitOutcome.Committed ? 1 : 0, await InstanceCountAsync(h));
        }
    }

    [Fact]
    public async Task A_failing_firing_backs_off_and_the_retry_starts_a_new_instance_id()
    {
        var (h, _) = await DeployAsync(Cycle("R/PT1H"));
        await using var __ = h;
        var attempted = new List<Guid>();
        h.Store.BeforeCommit = commit =>
        {
            attempted.Add(commit.InstanceId);
            return attempted.Count == 1 ? throw new InvalidOperationException("database gone") : Task.FromResult<CommitOutcome?>(null);
        };

        await h.AdvanceAsync(TimeSpan.FromHours(1));

        var job = Assert.Single(await h.JobsAsync());
        Assert.Equal((1, T0.AddHours(1).AddSeconds(10), null), (job.Attempts, job.DueAt, job.LockedBy));
        Assert.Equal(0, await InstanceCountAsync(h));

        await h.AdvanceAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(2, attempted.Distinct().Count());
        Assert.Equal(1, await InstanceCountAsync(h));
        // Back on the grid after the delayed firing.
        Assert.Equal(T0.AddHours(2), Assert.Single(await h.JobsAsync()).DueAt);
    }

    [Fact]
    public async Task A_cycle_whose_next_occurrence_cannot_be_computed_stops_with_a_warning()
    {
        var (h, _) = await DeployAsync(Cycle("R/PT1H"));
        await using var __ = h;
        await h.ScalarAsync<int>(
            "UPDATE job SET payload = @payload::jsonb RETURNING 1",
            new { payload = new TimerStartPayload(new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero), 1, 0, 0, 0, null).ToJson() });

        await h.AdvanceAsync(TimeSpan.FromHours(1));

        Assert.Equal(1, await InstanceCountAsync(h));
        Assert.Empty(await h.JobsAsync());
        Assert.Single(h.Logs.Named("TimerStartCycleStopped"));
    }

    [Fact]
    public async Task A_lost_timer_start_job_is_logged_by_the_executor()
    {
        var (h, _) = await DeployAsync(Cycle("R/PT1H"));
        await using var __ = h;
        h.Store.BeforeCommit = async _ =>
        {
            h.Store.BeforeCommit = null;
            await h.DeployAsync(Processes.UserTask);                       // cancels the job being fired
            return null;
        };

        await h.AdvanceAsync(TimeSpan.FromHours(1));

        Assert.Equal(0, await InstanceCountAsync(h));
        Assert.Empty(await h.JobsAsync());
        Assert.Single(h.Logs.Named("TimerStartJobGone"));
    }

    [Fact]
    public async Task Instance_that_ends_in_its_first_command_is_started_from_a_timer_too()
    {
        var (h, _) = await DeployAsync("""
            <startEvent id="ts"><timerEventDefinition><timeCycle>R/PT1H</timeCycle></timerEventDefinition></startEvent>
            <sequenceFlow id="f1" sourceRef="ts" targetRef="e"/><endEvent id="e"/>
            """);
        await using var __ = h;

        await h.AdvanceAsync(TimeSpan.FromHours(1));

        Assert.Equal(1, await h.ScalarAsync<long>("SELECT count(*) FROM instance_summary"));
        Assert.Equal(T0.AddHours(2), Assert.Single(await h.JobsAsync()).DueAt);
    }

    [Fact]
    public void Payload_round_trips_a_cycle_with_its_offset_and_calendar_interval()
    {
        var cycle = new TimerCycle(
            new DateTimeOffset(2026, 1, 31, 23, 30, 0, TimeSpan.FromHours(3)), new IsoDuration(1, 2, 3, TimeSpan.FromMinutes(4)), 7);

        var json = TimerStartPayload.From(cycle).ToJson();
        var back = TimerStartPayload.Parse(json).ToCycle();

        Assert.Equal(cycle, back);
        Assert.Equal(TimeSpan.FromHours(3), back.Start.Offset);
        Assert.Equal(
            """{"start":"2026-01-31T23:30:00+03:00","years":1,"months":2,"days":3,"timeTicks":2400000000,"repetitions":7}""",
            json);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"start":"2026-01-01T00:00:00Z","years":0,"months":0,"days":0,"repetitions":null}""")]
    [InlineData("""{"start":"2026-01-01T00:00:00Z","years":0,"months":0,"days":0,"timeTicks":10000000,"repetitions":null,"extra":1}""")]
    [InlineData("""{"start":"2026-01-01T00:00:00Z","years":0,"months":0,"days":0,"timeTicks":0,"repetitions":null}""")]
    [InlineData("""{"start":"2026-01-01T00:00:00Z","years":0,"months":0,"days":-1,"timeTicks":10000000,"repetitions":null}""")]
    public void Unreadable_payload_is_refused(string json) =>
        Assert.ThrowsAny<JsonException>(() => TimerStartPayload.Parse(json));
}
