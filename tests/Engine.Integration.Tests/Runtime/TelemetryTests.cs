using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Instances;
using Engine.Runtime;
using Engine.Runtime.History;
using Engine.Runtime.Telemetry;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Runtime;

public class TelemetryTests(PostgresFixture fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static MetricRecorder Record(RuntimeHarness h) => new(h.Services.GetRequiredService<EngineMetrics>().Meter);

    private async Task<RuntimeHarness> HarnessAsync(string body, Action<IServiceCollection>? configure = null)
    {
        var h = await RuntimeHarness.CreateAsync(fixture, configure);
        await h.DeployAsync(body);
        return h;
    }

    private static Func<Engine.Runtime.Jobs.ServiceTaskContext, CancellationToken, Task<JsonObject?>> Failing =>
        (_, _) => throw new InvalidOperationException("smtp down");

    [Fact]
    public async Task Command_outcomes_are_counted()
    {
        await using var h = await HarnessAsync(Processes.TwoTasks);
        using var recorder = Record(h);
        var id = await h.StartAsync();
        var t1 = Assert.Single(await h.TasksAsync(id));
        await h.Engine.CompleteUserTaskAsync(Tenant, t1.Id, null, "user", ct: Ct);

        await Assert.ThrowsAsync<ExecutionException>(() => h.Engine.CompleteUserTaskAsync(Tenant, t1.Id, null, "user", ct: Ct));

        Assert.Equal(1, recorder.Sum("engine.commands", ("command", "StartInstance"), ("outcome", "applied")));
        Assert.Equal(1, recorder.Sum("engine.commands", ("command", "CompleteUserTask"), ("outcome", "applied")));
        Assert.Equal(1, recorder.Sum("engine.commands", ("command", "CompleteUserTask"), ("outcome", "rejected")));
        var durations = recorder.Of("engine.command.duration");
        Assert.Equal(3, durations.Count);
        Assert.All(durations, duration => Assert.InRange(duration.Value, 0, 30));
        Assert.Equal(2, recorder.Of("engine.command.duration", ("command", "CompleteUserTask")).Count);
    }

    [Fact]
    public async Task Duplicate_unchanged_invalid_and_failed_commands_are_counted_apart()
    {
        await using var h = await HarnessAsync(Processes.TwoTasks);
        var id = await h.StartAsync();
        using var recorder = Record(h);
        await h.Engine.SetVariablesAsync(Tenant, id, new() { ["a"] = 1 }, "k", Ct);
        await h.Engine.SetVariablesAsync(Tenant, id, new() { ["a"] = 1 }, "k", Ct);
        var jobId = Guid.NewGuid();
        await h.Commands.ExecuteAsync(
            new(Tenant, InstanceTarget.Instance(id), new FireTimer(jobId)), Ct);
        await Assert.ThrowsAsync<EngineException>(() => h.Engine.CancelAsync(Tenant, id, "a\0b", ct: Ct));
        h.Store.BeforeCommit = _ => throw new InvalidOperationException("database gone");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => h.Engine.SetVariablesAsync(Tenant, id, new() { ["a"] = 2 }, ct: Ct));

        Assert.Equal(
            [
                ("CancelInstance", "rejected"), ("FireTimer", "unchanged"), ("SetVariables", "applied"),
                ("SetVariables", "duplicate"), ("SetVariables", "failed"),
            ],
            recorder.Of("engine.commands")
                .Select(m => ((string)m.Tags["command"]!, (string)m.Tags["outcome"]!)).Order());
    }

    // M8: a command its caller gave up on is not a failure of the engine.
    [Fact]
    public async Task A_cancelled_command_is_counted_as_cancelled()
    {
        await using var h = await HarnessAsync(Processes.TwoTasks);
        var id = await h.StartAsync();
        using var recorder = Record(h);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        var (listener, find) = Listen();
        using var _ = listener;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => h.Engine.SetVariablesAsync(Tenant, id, new() { ["a"] = 1 }, ct: cancelled.Token));

        Assert.Equal(1, recorder.Sum("engine.commands", ("command", "SetVariables"), ("outcome", "cancelled")));
        Assert.Equal(0, recorder.Sum("engine.commands", ("outcome", "failed")));
        var activity = Assert.Single(find("engine.instance_id", id.ToString()));
        Assert.Equal(("cancelled", ActivityStatusCode.Unset), (activity.GetTagItem("engine.outcome"), activity.Status));
    }

    [Fact]
    public async Task Conflicts_are_counted()
    {
        await using var h = await HarnessAsync(Processes.TwoBranches);
        var id = await h.StartAsync();
        using var recorder = Record(h);
        h.Store.BeforeCommit = async _ =>
        {
            h.Store.BeforeCommit = null;
            await h.CompleteTaskAsync(id, "b");
            return null;
        };

        await h.CompleteTaskAsync(id, "a");

        Assert.Equal(1, recorder.Sum("engine.command.conflicts"));
        Assert.Equal(1, recorder.Sum("engine.command.conflicts", ("command", "CompleteUserTask")));
        Assert.Equal(2, recorder.Sum("engine.commands", ("outcome", "applied")));
    }

    [Fact]
    public async Task Job_delay_is_recorded_in_seconds()
    {
        await using var h = await HarnessAsync(Processes.ServiceThenTask());
        await h.StartAsync();
        using var recorder = Record(h);
        h.Time.Advance(TimeSpan.FromSeconds(3));

        await h.Jobs.RunOnceAsync(Ct);

        var delay = Assert.Single(recorder.Of("engine.job.delay"));
        Assert.Equal(3.0, delay.Value);
        Assert.Equal("Service", delay.Tags["kind"]);
        Assert.Equal(1, recorder.Sum("engine.jobs.acquired", ("kind", "Service")));
    }

    [Fact]
    public async Task Failed_attempts_and_incidents_are_counted()
    {
        await using var h = await HarnessAsync(Processes.ServiceThenTask(retries: 2));
        await h.StartAsync();
        h.Handler.Behavior = Failing;
        using var recorder = Record(h);

        await h.RunJobsAsync();
        await h.AdvanceAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(1, recorder.Sum("engine.jobs.failed", ("final", false)));
        Assert.Equal(1, recorder.Sum("engine.jobs.failed", ("final", true)));
        Assert.Equal(1, recorder.Sum("engine.incidents.raised", ("code", "JobFailed")));
    }

    [Fact]
    public async Task An_abandoned_handler_is_counted_until_it_ends()
    {
        await using var h = await HarnessAsync(Processes.ServiceThenTask(retries: 3));
        await h.StartAsync(vars: new() { ["to"] = "ali" });
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stuck = new TaskCompletionSource<JsonObject?>(TaskCreationOptions.RunContinuationsAsynchronously);
        h.Handler.Behavior = (_, _) =>
        {
            entered.SetResult();
            return stuck.Task;                                     // never looks at its token
        };
        using var recorder = Record(h);

        var run = h.Jobs.RunOnceAsync(Ct);
        await entered.Task.WaitAsync(Ct);
        h.Time.Advance(TimeSpan.FromSeconds(30));
        await run.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(1, recorder.Sum("engine.jobs.abandoned"));

        stuck.SetResult(null);
        await Eventually.AssertAsync(() => Task.FromResult(recorder.Sum("engine.jobs.abandoned") == 0));
        Assert.Equal(2, recorder.Of("engine.jobs.abandoned").Count);
    }

    // A command that was never stored raised no incident.
    [Fact]
    public async Task Incidents_of_a_command_that_was_not_stored_are_not_counted()
    {
        await using var h = await HarnessAsync(Processes.NoMatch);
        using var recorder = Record(h);
        h.Store.BeforeCommit = _ =>
        {
            h.Store.BeforeCommit = null;
            throw new InvalidOperationException("database gone");
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => h.StartAsync(vars: new() { ["amount"] = 5 }));
        Assert.Equal(0, recorder.Sum("engine.incidents.raised"));

        await h.StartAsync(vars: new() { ["amount"] = 5 });
        Assert.Equal(1, recorder.Sum("engine.incidents.raised", ("code", "NoMatchingCondition")));
    }

    // F24: an instance a timer starts is a command like any other.
    [Fact]
    public async Task Timer_starts_are_counted_as_start_commands()
    {
        await using var h = await HarnessAsync("""
            <startEvent id="ts"><timerEventDefinition><timeDuration>PT1M</timeDuration></timerEventDefinition></startEvent>
            <sequenceFlow id="f1" sourceRef="ts" targetRef="x"/><exclusiveGateway id="x"/>
            <sequenceFlow id="f2" sourceRef="x" targetRef="t"><conditionExpression>${1 > 2}</conditionExpression></sequenceFlow>
            <userTask id="t"/><sequenceFlow id="f3" sourceRef="t" targetRef="e"/><endEvent id="e"/>
            """);
        using var recorder = Record(h);

        await h.AdvanceAsync(TimeSpan.FromMinutes(1));

        Assert.Equal(1, recorder.Sum("engine.commands", ("command", "StartInstance"), ("outcome", "applied")));
        Assert.Single(recorder.Of("engine.command.duration", ("command", "StartInstance")));
        Assert.Equal(1, recorder.Sum("engine.incidents.raised", ("code", "NoMatchingCondition")));
        Assert.Equal(1, recorder.Sum("engine.jobs.acquired", ("kind", "TimerStart")));
    }

    [Fact]
    public async Task Outbox_gauges_report_the_backlog()
    {
        await using var h = await HarnessAsync(
            Processes.UserTask, services => services.Configure<OutboxOptions>(options => options.BatchSize = 2));
        using var recorder = Record(h);
        recorder.RecordObservableInstruments();
        // Nothing to say before a dispatcher has looked.
        Assert.Empty(recorder.Of("engine.outbox.backlog"));
        for (var i = 0; i < 3; i++)
        {
            await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        }

        h.Time.Advance(TimeSpan.FromSeconds(40));
        await h.Services.GetRequiredService<OutboxDispatcher>().DispatchOnceAsync(Ct);
        recorder.RecordObservableInstruments();

        Assert.Equal(1, Assert.Single(recorder.Of("engine.outbox.backlog")).Value);
        Assert.Equal(40.0, Assert.Single(recorder.Of("engine.outbox.oldest_age")).Value);
        Assert.Equal(10, recorder.Sum("engine.outbox.dispatched"));

        await h.DispatchAsync();
        recorder.RecordObservableInstruments();
        Assert.Equal(0, recorder.Of("engine.outbox.backlog")[^1].Value);
        Assert.Equal(0, recorder.Of("engine.outbox.oldest_age")[^1].Value);
    }

    // The activities of the engine's source whose tag has the value. The source is shared by every test running.
    private static (ActivityListener Listener, Func<string, string, List<Activity>> Find) Listen()
    {
        var stopped = new ConcurrentQueue<Activity>();
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == EngineTelemetry.ActivitySourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = stopped.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);
        return (listener, (tag, value) => [.. stopped.Where(activity => Equals(activity.GetTagItem(tag)?.ToString(), value))]);
    }

    [Fact]
    public async Task Command_activity_carries_its_tags()
    {
        await using var h = await HarnessAsync(Processes.UserTask);
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" });
        var (listener, find) = Listen();
        using var _ = listener;

        await h.CompleteTaskAsync(id, "t");

        var activity = Assert.Single(find("engine.instance_id", id.ToString()));
        Assert.Equal("engine.command", activity.OperationName);
        Assert.Equal("t1", activity.GetTagItem("engine.tenant"));
        Assert.Equal("CompleteUserTask", activity.GetTagItem("engine.command"));
        Assert.Equal(1, activity.GetTagItem("engine.attempts"));
        Assert.Equal("applied", activity.GetTagItem("engine.outcome"));
        Assert.NotEqual(ActivityStatusCode.Error, activity.Status);
    }

    [Fact]
    public async Task Failed_commands_and_jobs_mark_their_activities_as_errors()
    {
        await using var h = await HarnessAsync(Processes.ServiceThenTask(retries: 3));
        var id = await h.StartAsync();
        var jobId = Assert.Single(await h.JobsAsync(id)).Id;
        var (listener, find) = Listen();
        using var _ = listener;
        h.Handler.Behavior = Failing;

        await h.Jobs.RunOnceAsync(Ct);
        await Assert.ThrowsAsync<ExecutionException>(
            () => h.Engine.RetryIncidentAsync(Tenant, Guid.NewGuid(), ct: Ct));
        h.Store.BeforeCommit = _ => throw new InvalidOperationException("database gone");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => h.Engine.SetVariablesAsync(Tenant, id, new() { ["a"] = 1 }, ct: Ct));

        var job = Assert.Single(find("engine.job_id", jobId.ToString()));
        Assert.Equal(("engine.job", "t1", "Service"), (job.OperationName, job.GetTagItem("engine.tenant"), job.GetTagItem("engine.job_kind")));
        Assert.Equal(ActivityStatusCode.Error, job.Status);
        var failed = Assert.Single(find("engine.instance_id", id.ToString()));
        Assert.Equal(("failed", ActivityStatusCode.Error), (failed.GetTagItem("engine.outcome"), failed.Status));
    }
}
