using System.Text.Json.Nodes;
using Engine.Core.Tests.Harness;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.History;
using Engine.Persistence.Outbox;
using Engine.Runtime.History;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Engine.Integration.Tests.Runtime;

public class HistoryTests(PostgresFixture fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static OutboxDispatcher Dispatcher(RuntimeHarness h) => h.Services.GetRequiredService<OutboxDispatcher>();

    private static OutboxStore Outbox(RuntimeHarness h) => h.Services.GetRequiredService<OutboxStore>();

    private static Task<long> OutboxRowsAsync(RuntimeHarness h) => h.ScalarAsync<long>("SELECT count(*) FROM outbox");

    private static Task<long> HistoryRowsAsync(RuntimeHarness h) => h.ScalarAsync<long>("SELECT count(*) FROM history_event");

    private static JsonObject Data(HistoryEntry entry) => JsonNode.Parse(entry.DataJson!)!.AsObject();

    private async Task<RuntimeHarness> HarnessAsync(
        string body = Processes.UserTask, Action<IServiceCollection>? configure = null, bool realTime = false)
    {
        var h = await RuntimeHarness.CreateAsync(fixture, configure, realTime);
        await h.DeployAsync(body);
        return h;
    }

    private static Task<Guid> StartUserTaskAsync(RuntimeHarness h) => h.StartAsync(vars: new() { ["initiator"] = "ali" });

    [Fact]
    public async Task History_is_written_in_effect_order()
    {
        await using var h = await HarnessAsync();
        var id = await StartUserTaskAsync(h);
        await h.CompleteTaskAsync(id, "t", new() { ["approved"] = true }, by: "ali");

        var history = await h.HistoryAsync(id);

        Assert.Equal(
            [
                (1L, 0, "InstanceStarted", null), (1L, 1, "ElementActivated", "s"), (1L, 2, "ElementCompleted", "s"),
                (1L, 3, "ElementActivated", "t"), (1L, 4, "UserTaskCreated", "t"),
                (2L, 0, "VariablesChanged", "t"), (2L, 1, "UserTaskCompleted", null), (2L, 2, "ElementCompleted", "t"),
                (2L, 3, "ElementActivated", "e"), (2L, 4, "ElementCompleted", "e"), (2L, 5, "InstanceEnded", null),
            ],
            history.Select(e => (e.InstanceVersion, e.Ordinal, e.Kind, e.ElementId)));
        Assert.All(history, entry => Assert.Equal(id, entry.InstanceId));
        Assert.All(history, entry => Assert.Equal(TimeSpan.Zero, entry.At.Offset));
        Assert.Equal(RuntimeHarness.StartTime, history[0].At);
        Assert.NotNull(history[1].TokenId);
        Assert.Null(history[0].TokenId);
        Assert.Equal(0, await OutboxRowsAsync(h));
    }

    [Fact]
    public async Task Who_completed_a_task_is_kept()
    {
        await using var h = await HarnessAsync();
        var id = await StartUserTaskAsync(h);
        var task = Assert.Single(await h.TasksAsync(id));
        await h.CompleteTaskAsync(id, "t", by: "ali");

        var completed = Assert.Single(await h.HistoryAsync(id), entry => entry.Kind == "UserTaskCompleted");

        Assert.Equal("ali", Data(completed)["completedBy"]!.GetValue<string>());
        Assert.Equal(task.Id, Data(completed)["taskId"]!.GetValue<Guid>());
    }

    [Fact]
    public async Task Instance_started_entry_keeps_business_key_and_variables()
    {
        await using var h = await HarnessAsync();
        var id = await h.StartAsync(vars: new() { ["initiator"] = "ali" }, businessKey: "bk-1");

        var started = (await h.HistoryAsync(id))[0];

        var data = Data(started);
        Assert.Equal(("bk-1", "s", "ali"), (
            data["businessKey"]!.GetValue<string>(),
            data["startEventId"]!.GetValue<string>(),
            data["variables"]!["initiator"]!.GetValue<string>()));
    }

    [Fact]
    public async Task History_is_tenant_scoped()
    {
        await using var h = await HarnessAsync();
        await h.Engine.DeployAsync("t2", BpmnXml.Wrap(Processes.UserTask, "p"), Ct);
        var id = await StartUserTaskAsync(h);
        var other = (await h.Engine.StartAsync("t2", "p", new() { ["initiator"] = "veli" }, ct: Ct)).InstanceId;
        await h.DispatchAsync();
        var history = h.Services.GetRequiredService<HistoryStore>();

        Assert.Empty(await history.ReadAsync("t2", id, Ct));
        Assert.Empty(await history.ReadAsync(Tenant, other, Ct));
        Assert.Equal(5, (await history.ReadAsync("t2", other, Ct)).Count);
        Assert.Equal(
            "t1,t2",
            await h.ScalarAsync<string>("SELECT string_agg(DISTINCT tenant_id, ',' ORDER BY tenant_id) FROM history_event"));
    }

    [Fact]
    public async Task Two_dispatchers_write_every_event_exactly_once()
    {
        await using var h = await HarnessAsync(
            configure: services => services.Configure<OutboxOptions>(options => options.BatchSize = 10));
        for (var i = 0; i < 50; i++)
        {
            var id = await StartUserTaskAsync(h);
            await h.CompleteTaskAsync(id, "t", new() { ["approved"] = true }, by: "ali");
        }

        Assert.Equal(100, await OutboxRowsAsync(h));

        var rows = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(async () =>
        {
            var total = 0;
            for (DispatchResult result; (result = await Dispatcher(h).DispatchOnceAsync(Ct)).Rows > 0;)
            {
                Assert.InRange(result.Rows, 1, 10);
                total += result.Rows;
            }

            return total;
        }, Ct)));

        Assert.Equal(100, rows.Sum());
        Assert.Equal(550, await HistoryRowsAsync(h));
        Assert.Equal(550, await h.ScalarAsync<long>(
            "SELECT count(*) FROM (SELECT DISTINCT instance_id, instance_version, ordinal FROM history_event) d"));
        Assert.Equal(0, await OutboxRowsAsync(h));
    }

    [Fact]
    public async Task Unreadable_outbox_row_is_set_aside_and_the_rest_is_dispatched()
    {
        await using var h = await HarnessAsync();
        var createdAt = RuntimeHarness.StartTime.AddDays(-1);
        await h.ScalarAsync<int>(
            """
            INSERT INTO outbox (tenant_id, kind, payload, created_at)
            VALUES ('t1', 'history', '{"instanceId":"not-a-guid"}', @createdAt) RETURNING 1
            """,
            new { createdAt });
        await StartUserTaskAsync(h);

        var result = await Dispatcher(h).DispatchOnceAsync(Ct);

        Assert.Equal(new DispatchResult(2, 5, 1), result);
        Assert.Equal(1, await OutboxRowsAsync(h));
        Assert.Equal("history_unreadable", await h.ScalarAsync<string>("SELECT kind FROM outbox"));
        Assert.Equal("t1", await h.ScalarAsync<string>("SELECT tenant_id FROM outbox"));
        Assert.Equal(createdAt, await h.ScalarAsync<DateTimeOffset>("SELECT created_at FROM outbox"));
        Assert.Contains("not-a-guid", await h.ScalarAsync<string>("SELECT payload::text FROM outbox"), StringComparison.Ordinal);
        var logged = Assert.Single(h.Logs.Named("OutboxRowsSetAside"));
        Assert.Contains("1", logged.Message, StringComparison.Ordinal);

        Assert.Equal(new DispatchResult(0, 0, 0), await Dispatcher(h).DispatchOnceAsync(Ct));
        Assert.Single(h.Logs.Named("OutboxRowsSetAside"));
    }

    [Fact]
    public async Task A_batch_of_only_unreadable_rows_writes_no_history()
    {
        await using var h = await HarnessAsync();
        await h.ScalarAsync<int>(
            "INSERT INTO outbox (tenant_id, kind, payload, created_at) VALUES ('t1', 'history', '[]', @at) RETURNING 1",
            new { at = RuntimeHarness.StartTime });

        Assert.Equal(new DispatchResult(1, 0, 1), await Dispatcher(h).DispatchOnceAsync(Ct));

        Assert.Equal(0, await HistoryRowsAsync(h));
        Assert.Equal("history_unreadable", await h.ScalarAsync<string>("SELECT kind FROM outbox"));
    }

    // A failure that is not about one row's data (here, the table is not as expected) loses nothing: the whole batch
    // stays in the outbox for a later round.
    [Fact]
    public async Task Failed_write_leaves_the_outbox_untouched()
    {
        await using var h = await HarnessAsync();
        await h.ScalarAsync<int>("ALTER TABLE history_event RENAME COLUMN data TO data_x; SELECT 1");
        await StartUserTaskAsync(h);
        await StartUserTaskAsync(h);

        await Assert.ThrowsAsync<PostgresException>(() => Dispatcher(h).DispatchOnceAsync(Ct));

        Assert.Equal(2, await h.ScalarAsync<long>("SELECT count(*) FROM outbox WHERE kind = 'history'"));
        Assert.Equal(0, await HistoryRowsAsync(h));

        await h.ScalarAsync<int>("ALTER TABLE history_event RENAME COLUMN data_x TO data; SELECT 1");
        Assert.Equal(10, (await Dispatcher(h).DispatchOnceAsync(Ct)).Events);
    }

    // One row whose events the table refuses must not hold up the history behind it (P15).
    [Fact]
    public async Task A_row_the_history_refuses_is_set_aside_and_the_rest_is_dispatched()
    {
        await using var h = await HarnessAsync();
        await h.Engine.DeployAsync("t2", BpmnXml.Wrap(Processes.UserTask, "p"), Ct);
        var first = await StartUserTaskAsync(h);
        var poisoned = await StartUserTaskAsync(h);
        var last = (await h.Engine.StartAsync("t2", "p", new() { ["initiator"] = "veli" }, ct: Ct)).InstanceId;
        await h.ScalarAsync<int>(
            $"ALTER TABLE history_event ADD CONSTRAINT boom CHECK (NOT (instance_id = '{poisoned}' AND ordinal = 3)); SELECT 1");

        var result = await Dispatcher(h).DispatchOnceAsync(Ct);

        Assert.Equal((3, 10, 1), (result.Rows, result.Events, result.SetAside));
        Assert.Equal(1, await OutboxRowsAsync(h));
        Assert.Equal("history_failed", await h.ScalarAsync<string>("SELECT kind FROM outbox"));
        Assert.Contains(poisoned.ToString(), await h.ScalarAsync<string>("SELECT payload::text FROM outbox"), StringComparison.Ordinal);
        Assert.Equal(10, await HistoryRowsAsync(h));
        Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM history_event WHERE instance_id = @poisoned", new { poisoned }));
        Assert.Equal(
            2,
            await h.ScalarAsync<long>(
                "SELECT count(DISTINCT instance_id) FROM history_event WHERE instance_id IN (@first, @last)", new { first, last }));
        var logged = Assert.Single(h.Logs.Named("OutboxRowFailed"));
        Assert.Equal("23514", Assert.IsType<PostgresException>(logged.Exception).SqlState);
        Assert.Contains("t1", logged.Message, StringComparison.Ordinal);
        Assert.Empty(h.Logs.Named("OutboxRowsSetAside"));
        Assert.Equal(new DispatchResult(0, 0, 0), await Dispatcher(h).DispatchOnceAsync(Ct));
    }

    [Fact]
    public async Task An_unreadable_row_and_a_refused_row_are_set_aside_under_their_own_kinds()
    {
        await using var h = await HarnessAsync();
        await h.ScalarAsync<int>(
            "INSERT INTO outbox (tenant_id, kind, payload, created_at) VALUES ('t1', 'history', '[]', @at) RETURNING 1",
            new { at = RuntimeHarness.StartTime });
        await StartUserTaskAsync(h);
        await h.ScalarAsync<int>("ALTER TABLE history_event ADD CONSTRAINT boom CHECK (kind <> 'InstanceStarted'); SELECT 1");

        var result = await Dispatcher(h).DispatchOnceAsync(Ct);

        Assert.Equal((2, 0, 2), (result.Rows, result.Events, result.SetAside));
        Assert.Equal(
            "history_failed,history_unreadable",
            await h.ScalarAsync<string>("SELECT string_agg(kind, ',' ORDER BY kind) FROM outbox"));
        Assert.Single(h.Logs.Named("OutboxRowFailed"));
        Assert.Single(h.Logs.Named("OutboxRowsSetAside"));
    }

    [Fact]
    public async Task Event_in_a_month_without_partition_lands_in_default()   // Review Focus 5
    {
        await using var h = await HarnessAsync(Processes.StraightThrough);
        h.Time.SetUtcNow(new DateTimeOffset(2031, 5, 10, 12, 0, 0, TimeSpan.Zero));
        await h.StartAsync();

        await Dispatcher(h).DispatchOnceAsync(Ct);

        Assert.Equal(
            "history_event_default",
            await h.ScalarAsync<string>("SELECT string_agg(DISTINCT tableoid::regclass::text, ',') FROM history_event"));
    }

    [Fact]
    public async Task Backlog_reports_rows_and_oldest_age()
    {
        await using var h = await HarnessAsync();
        Assert.Equal(new OutboxBacklog(0, null), await Outbox(h).GetBacklogAsync(h.Time.GetUtcNow(), Ct));

        await StartUserTaskAsync(h);
        await StartUserTaskAsync(h);
        h.Time.Advance(TimeSpan.FromSeconds(40));
        await StartUserTaskAsync(h);

        Assert.Equal(
            new OutboxBacklog(3, TimeSpan.FromSeconds(40)),
            await Outbox(h).GetBacklogAsync(h.Time.GetUtcNow(), Ct));
    }

    // A row set aside is not waiting to be dispatched: it must not age into an alarm (F16).
    [Fact]
    public async Task Backlog_leaves_set_aside_rows_out_and_spans_every_tenant()
    {
        await using var h = await HarnessAsync();
        await h.ScalarAsync<int>(
            """
            INSERT INTO outbox (tenant_id, kind, payload, created_at)
            VALUES ('t1', 'history_unreadable', '[]', @old), ('t2', 'history', '[]', @recent);
            SELECT 1
            """,
            new { old = RuntimeHarness.StartTime.AddDays(-10), recent = RuntimeHarness.StartTime.AddSeconds(-5) });

        Assert.Equal(
            new OutboxBacklog(1, TimeSpan.FromSeconds(5)),
            await Outbox(h).GetBacklogAsync(h.Time.GetUtcNow(), Ct));
    }

    [Fact]
    public async Task Backlog_counts_at_most_ten_thousand_rows_and_never_a_negative_age()
    {
        await using var h = await HarnessAsync();
        await h.ScalarAsync<int>(
            """
            INSERT INTO outbox (tenant_id, kind, payload, created_at)
            SELECT 't1', 'history', '[]', @later FROM generate_series(1, 10005);
            SELECT 1
            """,
            new { later = RuntimeHarness.StartTime.AddSeconds(30) });

        Assert.Equal(
            new OutboxBacklog(10_000, TimeSpan.Zero),
            await Outbox(h).GetBacklogAsync(h.Time.GetUtcNow(), Ct));
    }

    [Fact]
    public async Task Dispatcher_loop_drains_the_outbox()
    {
        await using var h = await HarnessAsync(realTime: true);
        var service = ActivatorUtilities.CreateInstance<OutboxDispatcherService>(h.Services);
        await service.StartAsync(Ct);

        await StartUserTaskAsync(h);

        await Eventually.AssertAsync(async () => await OutboxRowsAsync(h) == 0 && await HistoryRowsAsync(h) == 5);
        await service.StopAsync(Ct);
        service.Dispose();
    }

    [Fact]
    public async Task Dispatcher_loop_survives_a_failing_round()
    {
        await using var h = await HarnessAsync(
            realTime: true,
            configure: services => services.Configure<OutboxOptions>(options => options.PollInterval = TimeSpan.FromMilliseconds(20)));
        await h.ScalarAsync<int>("ALTER TABLE history_event RENAME COLUMN data TO data_x; SELECT 1");
        await StartUserTaskAsync(h);
        var service = ActivatorUtilities.CreateInstance<OutboxDispatcherService>(h.Services);
        await service.StartAsync(Ct);
        await Eventually.AssertAsync(() => Task.FromResult(h.Logs.Named("OutboxRoundFailed").Count > 0));

        await h.ScalarAsync<int>("ALTER TABLE history_event RENAME COLUMN data_x TO data; SELECT 1");

        await Eventually.AssertAsync(async () => await HistoryRowsAsync(h) == 5);
        await service.StopAsync(Ct);
        service.Dispose();
    }

    [Theory]
    [InlineData(nameof(OutboxOptions.BatchSize))]
    [InlineData(nameof(OutboxOptions.PollInterval))]
    public async Task Every_outbox_option_is_checked(string option)
    {
        await using var h = await HarnessAsync();
        var options = new OutboxOptions();
        if (option == nameof(OutboxOptions.BatchSize))
        {
            options.BatchSize = 0;
        }
        else
        {
            options.PollInterval = TimeSpan.Zero;
        }

        var error = Assert.Throws<ArgumentException>(() => ActivatorUtilities.CreateInstance<OutboxDispatcher>(
            h.Services, Microsoft.Extensions.Options.Options.Create(options)));
        Assert.Contains(option, error.Message, StringComparison.Ordinal);
    }
}
