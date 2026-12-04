using Engine.LoadTests;
using Engine.LoadTests.Client;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Hosting;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Processes;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Workloads;

namespace Engine.Integration.Tests.Load;

public sealed class WorkloadTests
{
    private static LoadProfile Full => LoadProfile.Read(LoadProfile.Full);

    private static LoadProfile Ci => LoadProfile.Read(LoadProfile.Ci);

    [Fact]
    public void Rates_at_the_spec_rate_are_the_spec_mix()
    {
        var rates = Workload.RatesFor(Full);

        Assert.Equal(1000, rates.Start, precision: 6);
        Assert.Equal(1000, rates.CompleteAssigned, precision: 6);
        Assert.Equal(1000, rates.CompleteGroup, precision: 6);
        Assert.Equal(150, rates.SetVariables, precision: 6);
        Assert.Equal(50, rates.Cancel, precision: 6);
        Assert.Equal(800, rates.ExpectedTimerJob, precision: 6);
        Assert.Equal(0.4, rates.ServiceRoute, precision: 6);
        Assert.Equal(0.4, rates.TimerRoute, precision: 6);
        Assert.Equal(0.2, rates.DirectRoute, precision: 6);
        Assert.Equal(SpecTargets.CommandsPerSecond, rates.ClientCommands + rates.ExpectedTimerJob, precision: 6);
    }

    [Fact]
    public void Rates_follow_the_profile_rate_and_only_the_spec_mix()
    {
        var ci = Workload.RatesFor(Ci);

        Assert.Equal(Ci.CommandsPerSecond * SpecTargets.Mix.Start, ci.Start, precision: 6);
        Assert.Equal(Ci.CommandsPerSecond, ci.ClientCommands + ci.ExpectedTimerJob, precision: 6);
        Assert.Equal(1.0, ci.ServiceRoute + ci.TimerRoute + ci.DirectRoute, precision: 6);
    }

    [Fact]
    public void Routes_hit_their_shares_exactly()
    {
        var routes = Enumerable.Range(0, 1000).Select(index => Workload.RouteFor(index, Ci)).GroupBy(route => route).ToDictionary(group => group.Key, group => group.Count());

        Assert.Equal(400, routes[LoadProcesses.Routes.Service]);
        Assert.Equal(400, routes[LoadProcesses.Routes.Timer]);
        Assert.Equal(200, routes[LoadProcesses.Routes.Direct]);
        // The seeder and the new starts use one function (J2).
        Assert.All(Enumerable.Range(0, 50), index => Assert.Equal(RouteSequence.ForInstance(index, Ci), Workload.RouteFor(index, Ci)));
    }

    [Fact]
    public void Every_tenant_and_every_short_stretch_of_starts_take_every_route()
    {
        // The feed works through the users tenant by tenant: a route that follows the tenant would give a run minutes of one route.
        var population = new Population(Ci);
        var seededReview = Enumerable.Range(0, Ci.ActiveInstances).Select(index => population.PlanFor(index)).Where(plan => !plan.AtApprove).ToList();
        Assert.Equal(Ci.Tenants, seededReview.Select(plan => plan.Owner.Tenant).Distinct().Count());
        Assert.All(
            seededReview.GroupBy(plan => plan.Owner.Tenant),
            tenant => Assert.Equal(3, tenant.Select(plan => plan.Route).Distinct().Count()));
        Assert.All(
            Enumerable.Range(0, 1000).GroupBy(index => population.PlanFor(index).Owner.Tenant),
            tenant => Assert.Equal(3, tenant.Select(index => Workload.RouteFor(index, Ci)).Distinct().Count()));
    }

    [Fact]
    public void Catalog_scenarios_validate()
    {
        Assert.Equal(
            ["baseline", "ramp", "keyed", "contention", "reads", "large-state", "slow-handler", "fairness", "outage", "telemetry", "deploy"],
            ScenarioCatalog.Names);
        foreach (var name in ScenarioCatalog.Names)
        {
            foreach (var profile in new[] { Full, Ci })
            {
                var changed = ScenarioCatalog.Apply(name, profile);

                Assert.Equal(profile.Name, changed.Name);
            }
        }

        // The catalog does not change the profile it is given.
        Assert.Empty(Full.RateSteps);
        Assert.NotEmpty(ScenarioCatalog.Apply(ScenarioCatalog.Ramp, Full).RateSteps);
    }

    [Fact]
    public void Scenarios_that_change_the_processes_or_the_mix_skip_the_mix_check()
    {
        var exempt = ScenarioCatalog.Scenarios.Where(scenario => !scenario.MixCheck).Select(scenario => scenario.Name);

        Assert.Equal(
            [ScenarioCatalog.Contention, ScenarioCatalog.SlowHandler, ScenarioCatalog.Fairness, ScenarioCatalog.Outage, ScenarioCatalog.Deploy],
            exempt);
        Assert.True(ScenarioCatalog.Get(ScenarioCatalog.Baseline).MixCheck);
        Assert.Throws<ArgumentException>(() => ScenarioCatalog.Get("nosuch"));
    }

    [Fact]
    public void Scenarios_change_what_the_catalog_says_and_nothing_else()
    {
        var reads = ScenarioCatalog.Apply(ScenarioCatalog.Reads, Ci);
        Assert.Equal(Ci.AssigneeListsPerSecond * 10, reads.AssigneeListsPerSecond);
        Assert.Equal(0.5, reads.EndedInstanceReadShare);
        Assert.Equal(Ci.CommandsPerSecond, reads.CommandsPerSecond);
        Assert.True(ScenarioCatalog.Apply(ScenarioCatalog.Keyed, Ci).IdempotencyKeys);
        Assert.Equal(1, ScenarioCatalog.Apply(ScenarioCatalog.LargeState, Ci).LargeShare);
        Assert.True(ScenarioCatalog.Apply(ScenarioCatalog.Contention, Ci).ParallelStartsOnly);
        var fairness = ScenarioCatalog.Apply(ScenarioCatalog.Fairness, Ci);
        Assert.Equal(Population.TenantName(1), fairness.HotTenant);
        Assert.Equal(0.5, fairness.HotTenantShare);
        Assert.Equal(5, ScenarioCatalog.Apply(ScenarioCatalog.Ramp, Ci).RateSteps.Count);
        Assert.Contains(
            ScenarioCatalog.Get(ScenarioCatalog.SlowHandler).HostArguments,
            argument => argument.Contains(nameof(LoadHandlerMode.Ignore), StringComparison.Ordinal));

        // Nothing else: every other member of the profile is the profile's own.
        var changes = new Dictionary<string, string[]>
        {
            [ScenarioCatalog.Ramp] = [nameof(LoadProfile.RateSteps)],
            [ScenarioCatalog.Keyed] = [nameof(LoadProfile.IdempotencyKeys)],
            [ScenarioCatalog.Contention] = [nameof(LoadProfile.ParallelStartsOnly)],
            [ScenarioCatalog.Reads] =
            [
                nameof(LoadProfile.AssigneeListsPerSecond), nameof(LoadProfile.GroupListsPerSecond), nameof(LoadProfile.InstanceReadsPerSecond),
                nameof(LoadProfile.EndedInstanceReadShare),
            ],
            [ScenarioCatalog.LargeState] = [nameof(LoadProfile.LargeShare)],
            [ScenarioCatalog.Fairness] = [nameof(LoadProfile.HotTenant), nameof(LoadProfile.HotTenantShare)],
        };
        foreach (var name in ScenarioCatalog.Names)
        {
            var changed = ScenarioCatalog.Apply(name, Ci);
            var differing = typeof(LoadProfile).GetProperties()
                .Where(property => !Equivalent(property.GetValue(Ci), property.GetValue(changed)))
                .Select(property => property.Name);
            Assert.Equal(changes.GetValueOrDefault(name, []).Order(), differing.Order());
        }
    }

    private static bool Equivalent(object? a, object? b) =>
        a is System.Collections.IEnumerable first && b is System.Collections.IEnumerable second && a is not string
            ? first.Cast<object>().SequenceEqual(second.Cast<object>())
            : Equals(a, b);

    [Fact]
    public void Plans_have_the_rates_of_the_mix_and_one_name_each()
    {
        var profile = Ci;
        var population = new Population(profile);
        var tokens = new TokenBook(population, LoadTokens.FromKeyText(LoadTokens.NewKeyText()), TimeSpan.FromMinutes(1));
        using var client = new EngineClient([new Uri("http://127.0.0.1:1")], tokens, connections: 1, idempotencyKeys: false);
        var feed = new TaskFeed(client, population, TaskFeed.CapacityFor(profile.CommandsPerSecond));

        var plans = Workload.PlansFor(profile, client, feed, population);

        var rates = Workload.RatesFor(profile);
        Assert.Equal(plans.Count, plans.Select(plan => plan.Name).Distinct().Count());
        Assert.Equal(rates.Start, plans.Single(plan => plan.Name == Workload.Names.Start).RatePerSecond, precision: 6);
        Assert.Equal(rates.ClientCommands, plans.Where(plan => plan.Class is ActionClass.Command or ActionClass.Composite).Sum(plan => plan.RatePerSecond), precision: 6);
        Assert.Equal(ActionClass.Composite, plans.Single(plan => plan.Name == Workload.Names.CompleteGroup).Class);
        Assert.Equal(profile.AssigneeListsPerSecond, plans.Single(plan => plan.Name == Workload.Names.ListAssigned).RatePerSecond);
        Assert.Equal(Workload.TotalRate(profile), plans.Sum(plan => plan.RatePerSecond), precision: 6);
        Assert.Equal(
            Workload.RatesFor(profile).Start * 2,
            Workload.PlansFor(profile, client, feed, population, factor: 2).Single(plan => plan.Name == Workload.Names.Start).RatePerSecond,
            precision: 6);
    }

    [Fact]
    public async Task An_action_that_finds_the_feed_empty_is_starved_and_sends_nothing()
    {
        var profile = Ci;
        var population = new Population(profile);
        var tokens = new TokenBook(population, LoadTokens.FromKeyText(LoadTokens.NewKeyText()), TimeSpan.FromMinutes(1));
        // Nothing listens at this address: a request would be a failure, not a starved call.
        using var client = new EngineClient([new Uri("http://127.0.0.1:1")], tokens, connections: 1, idempotencyKeys: false);
        var feed = new TaskFeed(client, population, TaskFeed.CapacityFor(profile.CommandsPerSecond));
        var plans = Workload.PlansFor(profile, client, feed, population);

        foreach (var name in new[] { Workload.Names.CompleteAssigned, Workload.Names.CompleteGroup, Workload.Names.SetVariables, Workload.Names.Cancel, Workload.Names.GetInstance })
        {
            Assert.Equal(ActionOutcome.Starved, await plans.Single(plan => plan.Name == name).Run(TestContext.Current.CancellationToken));
        }

        Assert.Empty(client.Failures);
    }
}
