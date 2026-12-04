using System.Text.Json.Nodes;
using Engine.Integration.Tests.Infrastructure;
using Engine.LoadTests;
using Engine.LoadTests.Database;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Processes;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Seeding;
using Engine.Runtime.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Load;

/// <summary>
/// Spec 5.12 limits the rows each step writes, not their mean over a run (J5). Each step of the load processes runs alone on a fresh
/// instance and the rows it writes in the command tables (partitions summed, J4; not the outbox, not the history) are counted from the
/// server's table statistics, the same way a run counts them (<see cref="DatabaseStats.Diff"/>).
/// </summary>
public sealed class RowsPerStepTests : DatabaseTest
{
    private const string CompletedBy = "rows-per-step";
    private const string ReviewedValue = "yes";

    // Past the profile's timer delay, far before the 30-day boundary timer.
    private static readonly TimeSpan PastTheTimer = TimeSpan.FromMinutes(1);

    private readonly PostgresFixture _fixture;
    private readonly LoadProfile _profile = LoadProfile.Read(LoadProfile.Ci);

    public RowsPerStepTests(PostgresFixture fixture)
        : base(fixture) => _fixture = fixture;

    [Fact]
    // The main process only: the start of load-parallel (one instance and ten jobs in one step, the contention scenario) is not measured.
    public async Task Every_step_of_the_main_load_process_writes_at_most_the_rows_the_spec_allows()
    {
        await using var h = await RuntimeHarness.CreateAsync(
            _fixture,
            services => services.AddKeyedSingleton<IServiceTaskHandler>(LoadProcesses.HandlerType, new RecordingHandler()),
            database: Database);
        var population = new Population(_profile);
        await new Seeder(h.Engine, population, _profile).DeployAsync(Ct);
        var stats = new DatabaseStats(Db);
        var rows = new Dictionary<string, double>(StringComparer.Ordinal);
        var plan = population.PlanFor(0);
        var tenant = plan.Owner.Tenant;

        async Task<T> MeasureAsync<T>(string step, Func<Task<T>> run)
        {
            var before = await SettledSnapshotAsync(stats);
            var result = await run();
            var after = await SettledSnapshotAsync(stats);
            rows[step] = DatabaseStats.Diff(before, after, commands: 1).RowsWrittenPerCommand!.Value;
            return result;
        }

        async Task<Guid> StartAsync(string step, bool atApprove, string route) => await MeasureAsync(step, async () =>
            (await h.Engine.StartAsync(tenant, LoadProcesses.MainKey, Payloads.Variables(plan with { AtApprove = atApprove, Route = route }, _profile), ct: Ct)).InstanceId);

        async Task CompleteAsync(string step, Guid instance, string element) => await MeasureAsync(step, async () =>
        {
            // The harness reads its own tenant's tasks; the load processes run in the population's tenants.
            var task = await ScalarAsync<Guid>("SELECT id FROM user_task WHERE instance_id = @instance AND element_id = @element", new { instance, element });
            var variables = new JsonObject { [LoadProcesses.Variables.Reviewed] = ReviewedValue };
            return await h.Engine.CompleteUserTaskAsync(tenant, task, variables, CompletedBy, ct: Ct);
        });

        // A start at review: the instance, its task and the boundary timer of the review.
        var service = await StartAsync("start at review", atApprove: false, LoadProcesses.Routes.Service);
        await StartAsync("start at approve", atApprove: true, LoadProcesses.Routes.Direct);
        var timer = await StartAsync("start at review (timer route)", atApprove: false, LoadProcesses.Routes.Timer);
        var direct = await StartAsync("start at review (direct route)", atApprove: false, LoadProcesses.Routes.Direct);

        await CompleteAsync("complete review, service route", service, LoadProcesses.Review);
        await CompleteAsync("complete review, timer route", timer, LoadProcesses.Review);
        await CompleteAsync("complete review, direct route", direct, LoadProcesses.Review);

        // The worker steps include the job's acquisition (one UPDATE of the job), which is a write of its own before the commit.
        await MeasureAsync("CompleteJob (with its acquisition)", h.RunJobsAsync);
        await MeasureAsync("FireTimer (with its acquisition)", async () =>
        {
            await h.AdvanceAsync(PastTheTimer);
            return 0;
        });

        await CompleteAsync("complete approve (the instance ends)", direct, LoadProcesses.Approve);
        await MeasureAsync("SetVariables", async () =>
            await h.Engine.SetVariablesAsync(tenant, service, new JsonObject { [LoadProcesses.Variables.Touched] = true }, ct: Ct));
        await MeasureAsync("CancelInstance", async () => await h.Engine.CancelAsync(tenant, timer, CompletedBy, ct: Ct));

        foreach (var (step, written) in rows)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{step}: {written} rows");
        }

        Assert.All(rows, row => Assert.True(
            row.Value <= SpecTargets.MaxRowsPerStep && row.Value > 0,
            $"{row.Key} wrote {row.Value} rows; the spec allows {SpecTargets.MaxRowsPerStep} per step."));
    }

    // Statistics reach the server when a session ends or goes idle for a while. Closing the idle connections ends the engine's
    // sessions, and the snapshot is taken once no other client session of this database is left: every write before it is counted.
    private async Task<DbSnapshot> SettledSnapshotAsync(DatabaseStats stats)
    {
        Db.Clear();
        await Eventually.AssertAsync(async () => await ScalarAsync<long>(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid() AND backend_type = 'client backend'") == 0);
        return await stats.SnapshotAsync(Ct);
    }
}
