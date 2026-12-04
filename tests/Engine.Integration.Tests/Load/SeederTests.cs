using Engine.Integration.Tests.Infrastructure;
using Engine.LoadTests.Database;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Processes;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Results;
using Engine.LoadTests.Seeding;

namespace Engine.Integration.Tests.Load;

public sealed class SeederTests : DatabaseTest
{
    // Small enough to seed in a second, large enough for exact shares of every kind (the mix has fifths).
    private const int Instances = 200;
    private const string Commit = "0123abc";

    private readonly PostgresFixture _fixture;

    public SeederTests(PostgresFixture fixture)
        : base(fixture) => _fixture = fixture;

    private static LoadProfile SmallProfile() => LoadProfile.Read(LoadProfile.Ci, $"--Load:ActiveInstances={Instances}");

    private async Task<(DatasetInfo Info, LoadProfile Profile)> SeedAsync(int parallelism = 4)
    {
        await using var harness = await RuntimeHarness.CreateAsync(_fixture, database: Database);
        var profile = SmallProfile();
        var seeder = new Seeder(harness.Engine, new Population(profile), profile);
        await seeder.DeployAsync(Ct);
        var info = await seeder.SeedAsync(parallelism, Commit, progress: null, Ct);
        await harness.DispatchAsync();
        return (info, profile);
    }

    [Fact]
    public async Task Seed_is_the_stationary_half_and_half()
    {
        var (info, profile) = await SeedAsync();

        Assert.Equal(Instances, await ScalarAsync<long>("SELECT count(*) FROM process_instance"));
        Assert.Equal(Instances / 2, await ScalarAsync<long>(
            "SELECT count(*) FROM user_task WHERE element_id = @e AND assignee IS NOT NULL", new { e = LoadProcesses.Review }));
        Assert.Equal(Instances / 2, await ScalarAsync<long>(
            "SELECT count(*) FROM user_task WHERE element_id = @e AND assignee IS NULL AND cardinality(candidate_groups) = 1",
            new { e = LoadProcesses.Approve }));
        Assert.Equal(Instances / 2, await ScalarAsync<long>("SELECT count(*) FROM job WHERE kind = 'Timer'"));
        Assert.Equal(0, await ScalarAsync<long>("SELECT count(*) FROM instance_summary"));
        Assert.Equal(0, await ScalarAsync<long>("SELECT count(*) FROM incident"));
        Assert.Equal(Instances, info.Instances);
        Assert.Equal(Instances / 2, info.AtReview);
        Assert.Equal(Instances / 2, info.AtApprove);
        Assert.Equal(profile.Name, info.Profile);
        Assert.Equal(Commit, info.Commit);
        Assert.False(info.Used);
        Assert.Equal(await new DatasetReader(Db).CountsAsync(exact: true, Ct), new DatasetCounts(info.Instances, info.AtReview, info.AtApprove));
    }

    [Fact]
    public async Task Seeded_instances_carry_the_route_and_the_wait_in_the_mix_shares()
    {
        await SeedAsync();

        // Every state has the timer delay; the review half (100 instances) is split 40 service / 40 timer / 20 direct (J2).
        var delay = LoadProfile.Read(LoadProfile.Ci).TimerDelay;
        Assert.Equal(Instances, await ScalarAsync<long>(
            "SELECT count(*) FROM process_instance WHERE state::text LIKE @pattern", new { pattern = $"%{delay}%" }));
        foreach (var (route, expected) in new[]
        {
            (LoadProcesses.Routes.Service, 40), (LoadProcesses.Routes.Timer, 40), (LoadProcesses.Routes.Direct, 20),
        })
        {
            Assert.Equal(expected, await ScalarAsync<long>(
                """
                SELECT count(*) FROM process_instance i
                JOIN user_task t ON t.instance_id = i.id AND t.tenant_id = i.tenant_id
                WHERE t.element_id = @review AND i.state::text LIKE @pattern
                """,
                new { review = LoadProcesses.Review, pattern = $"%\"{route}\"%" }));
        }
    }

    [Fact]
    public async Task Seeded_state_sizes_follow_the_profile()
    {
        var (_, profile) = await SeedAsync();

        // The share itself is PopulationTests'; here the stored states are what the plans say.
        var population = new Population(profile);
        var large = Enumerable.Range(0, Instances).LongCount(index => population.PlanFor(index).Large);
        Assert.True(large > 0);
        // The stored size (after any compression), not the text size: an incompressible payload stays as large as it is (J1).
        Assert.Equal(large, await ScalarAsync<long>(
            "SELECT count(*) FROM process_instance WHERE pg_column_size(state) > @size", new { size = profile.LargePayloadBytes * 0.9 }));
        Assert.Equal(Instances - large, await ScalarAsync<long>(
            "SELECT count(*) FROM process_instance WHERE pg_column_size(state) < @size", new { size = profile.PayloadBytes * 2 }));
        Assert.True(await ScalarAsync<long>(
            """
            SELECT pg_total_relation_size(c.reltoastrelid) FROM pg_class c WHERE c.oid = 'process_instance'::regclass
            """) > 0, "The large states did not go through TOAST.");
    }

    [Fact]
    public async Task Run_refuses_a_dataset_that_does_not_match()
    {
        var (info, profile) = await SeedAsync();
        var counts = await new DatasetReader(Db).CountsAsync(exact: true, Ct);

        Assert.Empty(DatasetInfo.Check(info, profile, counts, info.SeededAt.AddMinutes(1)));
        Assert.Contains("no dataset", Assert.Single(DatasetInfo.Check(null, profile, counts, info.SeededAt)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("profile", Assert.Single(DatasetInfo.Check(
            info with { Profile = LoadProfile.Full }, profile, counts, info.SeededAt)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("used", Assert.Single(DatasetInfo.Check(
            info with { Used = true }, profile, counts, info.SeededAt)), StringComparison.OrdinalIgnoreCase);
        // A dataset of the earlier layout (stage and large state by tenant) is not what the new starts of a run are planned like.
        Assert.Equal(Population.Layout, info.PopulationLayout);
        Assert.Contains("layout", Assert.Single(DatasetInfo.Check(
            info with { PopulationLayout = 1 }, profile, counts, info.SeededAt)), StringComparison.Ordinal);
        // The dataset keeps its large-state share, so that large-state cannot run on a dataset seeded with the profile's share.
        Assert.Equal(profile.LargeShare, info.LargeShare);
        Assert.Contains("large-state", Assert.Single(DatasetInfo.Check(
            info, ScenarioCatalog.Apply(ScenarioCatalog.LargeState, profile), counts, info.SeededAt)), StringComparison.Ordinal);
        Assert.Contains("instances", Assert.Single(DatasetInfo.Check(
            info, profile, counts with { Instances = counts.Instances - 1 }, info.SeededAt)), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("age", Assert.Single(DatasetInfo.Check(
            info, profile, counts, info.SeededAt + profile.DatasetMaxAge + TimeSpan.FromSeconds(1))), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("profile", Assert.Single(DatasetInfo.Check(
            info with { Instances = info.Instances + 1, AtReview = info.AtReview + 1 },
            profile, counts with { Instances = counts.Instances + 1, AtReview = counts.AtReview + 1 }, info.SeededAt)),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task An_estimate_is_checked_within_the_tolerance_and_sums_only()
    {
        var (info, profile) = await SeedAsync();
        var estimate = new DatasetCounts(info.Instances, info.AtReview + info.AtApprove, 0, Estimated: true);

        Assert.Empty(DatasetInfo.Check(info, profile, estimate, info.SeededAt));
        var inside = (long)(info.Instances * (1 + (RunRules.EstimateTolerance / 2)));
        Assert.Empty(DatasetInfo.Check(info, profile, estimate with { Instances = inside }, info.SeededAt));
        var outside = (long)Math.Ceiling(info.Instances * (1 + (RunRules.EstimateTolerance * 2)));
        Assert.Contains("instances", Assert.Single(DatasetInfo.Check(
            info, profile, estimate with { Instances = outside }, info.SeededAt)), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_clone_of_the_dataset_file_is_unused_and_keeps_the_facts()
    {
        var (info, _) = await SeedAsync();
        var directory = Directory.CreateTempSubdirectory("load-datasets-").FullName;
        try
        {
            await DatasetFile.WriteAsync(directory, "engine_load_seed_ci", info with { Used = true }, Ct);

            await DatasetFile.CloneAsync(directory, "engine_load_seed_ci", "engine_load_ci_1", Ct);

            var clone = await DatasetFile.ReadAsync(directory, "engine_load_ci_1", Ct);
            Assert.Equal(info, clone);
            Assert.Null(await DatasetFile.ReadAsync(directory, "engine_load_ci_2", Ct));
            Assert.True((await DatasetFile.ReadAsync(directory, "engine_load_seed_ci", Ct))!.Used, "The template's file must not change.");
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task A_second_seed_into_a_database_with_instances_is_refused()
    {
        await SeedAsync();

        Assert.True(await new DatasetReader(Db).CountsAsync(exact: true, Ct) is { Instances: > 0 });
        var failure = Assert.Throws<InvalidOperationException>(() => Seeder.RequireEmpty(new DatasetCounts(Instances, 1, 1)));
        Assert.Contains("instances", failure.Message, StringComparison.OrdinalIgnoreCase);
        Seeder.RequireEmpty(new DatasetCounts(0, 0, 0));
    }

    [Fact]
    public void The_seed_pool_holds_every_parallel_start_and_the_worker_of_the_seeding_host()
    {
        // J13: parallelism 32 against the worker-only pool of 24 queued 3774 pool requests in 1000 starts.
        Assert.Equal(32 + 24, Seeder.PoolSizeFor(32));
        Assert.True(Seeder.PoolSizeFor(8) > 8);
    }
}
