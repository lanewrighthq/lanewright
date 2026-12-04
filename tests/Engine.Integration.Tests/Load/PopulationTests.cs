using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Engine.LoadTests;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Processes;
using Engine.LoadTests.Profiles;

namespace Engine.Integration.Tests.Load;

public sealed class PopulationTests
{
    // The most an entropy coder may save on the payload. Text carries fewer than 8 bits in a character: base64 carries 6, so a
    // coder saves a quarter at best. What J1 is after is repetition, which the LZ method of PostgreSQL (pglz) works on: the seeder
    // tests check the stored size of the state, which is what counts.
    private const double MaxCompressionSaving = 0.30;

    // What a payload of one repeated character saves: the case J1 found, which makes this test able to fail.
    private const double MinCompressionSavingOfRepeatedText = 0.90;

    // How far the serialized payload may be from the size the profile names.
    private const double SizeTolerance = 0.02;

    private static LoadProfile Ci => LoadProfile.Read(LoadProfile.Ci);

    [Fact]
    public void Plans_are_deterministic_and_hit_the_shares_exactly_over_the_dataset()
    {
        var profile = Ci;
        var population = new Population(profile);
        var plans = Enumerable.Range(0, profile.ActiveInstances).Select(i => population.PlanFor(i)).ToList();

        Assert.Equal(profile.ActiveInstances / 2, plans.Count(p => p.AtApprove));
        Assert.Equal((int)Math.Round(profile.ActiveInstances * profile.LargeShare), plans.Count(p => p.Large));
        var perTenant = plans.GroupBy(p => p.Owner.Tenant).Select(g => g.Count()).ToList();
        Assert.Equal(profile.Tenants, perTenant.Count);
        Assert.InRange(perTenant.Max() - perTenant.Min(), 0, 1);
        Assert.Equal(population.PlanFor(12_345), population.PlanFor(12_345));
        Assert.All(plans, plan => Assert.Contains(plan.Group, plan.Owner.Groups));
        Assert.All(plans, plan => Assert.Contains(plan.Owner, population.MembersOf(plan.Owner.Tenant, plan.Group)));
    }

    [Theory]
    [InlineData(LoadProfile.Ci)]
    [InlineData(LoadProfile.Full)]
    public void Every_tenant_has_both_stages_and_the_large_share_at_each_stage(string name)
    {
        // The feed works through the users tenant by tenant: a stage or a size that follows the tenant gives a run minutes of one kind.
        var profile = LoadProfile.Read(name);
        var population = new Population(profile);
        var cells = new Dictionary<(string Tenant, bool AtApprove), (long Count, long Large)>();
        for (long index = 0; index < profile.ActiveInstances; index++)
        {
            var plan = population.PlanFor(index);
            var cell = cells.GetValueOrDefault((plan.Owner.Tenant, plan.AtApprove));
            cells[(plan.Owner.Tenant, plan.AtApprove)] = (cell.Count + 1, cell.Large + (plan.Large ? 1 : 0));
        }

        var perTenant = profile.ActiveInstances / profile.Tenants;
        Assert.Equal(profile.Tenants * 2, cells.Count);
        Assert.All(cells, cell =>
        {
            Assert.Equal(perTenant / 2, cell.Value.Count);
            Assert.Equal((long)Math.Round(cell.Value.Count * profile.LargeShare), cell.Value.Large);
        });
    }

    [Fact]
    public void Every_owner_has_both_stages_and_large_states_move_from_owner_to_owner()
    {
        var profile = Ci;
        var population = new Population(profile);
        var plans = Enumerable.Range(0, profile.ActiveInstances).Select(i => population.PlanFor(i)).ToList();

        Assert.All(plans.GroupBy(plan => plan.Owner), owner => Assert.Equal(2, owner.Select(plan => plan.AtApprove).Distinct().Count()));
        Assert.All(plans.GroupBy(plan => plan.Owner), owner => Assert.Contains(owner, plan => plan.Large));
        Assert.All(plans.GroupBy(plan => plan.Owner), owner => Assert.Contains(owner, plan => !plan.Large));
        Assert.All(plans.GroupBy(plan => (plan.Owner, plan.Group)), owner => Assert.Equal(2, owner.Select(plan => plan.AtApprove).Distinct().Count()));
    }

    [Fact]
    public void Group_names_are_the_same_in_every_tenant()
    {
        var profile = Ci;
        var population = new Population(profile);

        Assert.Equal(profile.Tenants, population.Tenants.Count);
        Assert.Equal(profile.Groups, population.GroupNames.Count);
        Assert.Equal(profile.Tenants * profile.UsersPerTenant, population.Users.Count);
        Assert.All(population.Tenants, tenant =>
            Assert.All(population.GroupNames, group => Assert.NotEmpty(population.MembersOf(tenant, group))));
    }

    [Fact]
    public void Routes_follow_the_mix_shares_exactly_over_the_review_half()
    {
        var profile = Ci;
        var population = new Population(profile);
        var review = Enumerable.Range(0, profile.ActiveInstances).Select(i => population.PlanFor(i)).Where(p => !p.AtApprove).ToList();

        // Starts and completions are 25 % and 25 % + 25 % of the commands, so 0.2 / 0.25 of the starts take a timer or a
        // service task (split by the profile); the rest go straight on.
        var viaWorker = SpecTargets.Mix.TimerJob / (SpecTargets.Mix.Complete / 2);
        var service = viaWorker * profile.ServiceShareOfTimerJob;
        Assert.Equal((int)Math.Round(review.Count * service), review.Count(p => p.Route == LoadProcesses.Routes.Service));
        Assert.Equal((int)Math.Round(review.Count * (viaWorker - service)), review.Count(p => p.Route == LoadProcesses.Routes.Timer));
        Assert.Equal((int)Math.Round(review.Count * (1 - viaWorker)), review.Count(p => p.Route == LoadProcesses.Routes.Direct));
    }

    [Fact]
    public void Route_sequence_is_exact_at_any_prefix_of_a_start_stream()
    {
        var profile = Ci;
        var routes = Enumerable.Range(0, 1_000).Select(i => RouteSequence.For(i, profile)).ToList();

        // Within one of the exact share at every prefix: the mix of a short run is the mix of a long one.
        foreach (var length in new[] { 10, 99, 250, 777, 1_000 })
        {
            var prefix = routes.Take(length).ToList();
            Assert.InRange(prefix.Count(r => r == LoadProcesses.Routes.Service), (length * 0.4) - 1, (length * 0.4) + 1);
            Assert.InRange(prefix.Count(r => r == LoadProcesses.Routes.Timer), (length * 0.4) - 1, (length * 0.4) + 1);
            Assert.InRange(prefix.Count(r => r == LoadProcesses.Routes.Direct), (length * 0.2) - 1, (length * 0.2) + 1);
        }
    }

    [Fact]
    public void Variables_carry_the_route_the_wait_and_the_owner_of_the_plan()
    {
        var profile = Ci;
        var population = new Population(profile);

        foreach (var index in new long[] { 0, 1, 2, 3 })
        {
            var plan = population.PlanFor(index);
            var variables = Payloads.Variables(plan, profile);

            Assert.Equal(plan.Owner.UserId, (string?)variables[LoadProcesses.Variables.Owner]);
            Assert.Equal(plan.Group, (string?)variables[LoadProcesses.Variables.Group]);
            Assert.Equal(plan.Route, (string?)variables[LoadProcesses.Variables.Route]);
            Assert.Equal(profile.TimerDelay, (string?)variables[LoadProcesses.Variables.TimerDelay]);
            Assert.Equal(plan.AtApprove, variables[LoadProcesses.Variables.SkipReview] is not null);
        }
    }

    [Fact]
    public void Payload_has_the_profile_size()
    {
        var profile = Ci;
        var population = new Population(profile);
        var small = population.PlanFor(Enumerable.Range(0, 100).First(i => !population.PlanFor(i).Large));
        var large = population.PlanFor(Enumerable.Range(0, 100).First(i => population.PlanFor(i).Large));

        AssertSize(Payloads.Variables(small, profile), profile.PayloadBytes);
        AssertSize(Payloads.Variables(large, profile), profile.LargePayloadBytes);
    }

    [Fact]
    public void Payload_does_not_compress_and_differs_per_instance()
    {
        var profile = Ci;
        var population = new Population(profile);
        var first = PayloadOf(population.PlanFor(0), profile);

        Assert.NotEqual(first, PayloadOf(population.PlanFor(1), profile));
        Assert.Equal(first, PayloadOf(population.PlanFor(0), profile));
        Assert.True(Saving(PayloadOf(population.PlanFor(5), profile)) < MaxCompressionSaving);
        Assert.True(Saving(new string('x', profile.PayloadBytes)) > MinCompressionSavingOfRepeatedText);
    }

    private static double Saving(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        using var gzip = new MemoryStream();
        using (var writer = new GZipStream(gzip, CompressionLevel.SmallestSize, leaveOpen: true))
        {
            writer.Write(bytes);
        }

        return 1 - ((double)gzip.Length / bytes.Length);
    }

    [Theory]
    [InlineData(LoadProfile.Full)]
    [InlineData(LoadProfile.Ci)]
    public void Profiles_in_the_repository_are_valid(string name)
    {
        var profile = LoadProfile.Read(name);

        Assert.Equal(name, profile.Name);
        Assert.Same(profile, profile.Validated());
        Assert.Equal(Labels.Indicative, profile.Label);
    }

    [Fact]
    public void The_full_profile_is_the_spec_scale()
    {
        var full = LoadProfile.Read(LoadProfile.Full);

        Assert.Equal(SpecTargets.ActiveInstances, full.ActiveInstances);
        Assert.Equal(SpecTargets.CommandsPerSecond, full.CommandsPerSecond);
    }

    [Fact]
    public void A_command_line_override_replaces_a_profile_value()
    {
        var profile = LoadProfile.Read(LoadProfile.Ci, "--Load:ActiveInstances=200", "--Load:Duration=00:00:05");

        Assert.Equal(200, profile.ActiveInstances);
        Assert.Equal(TimeSpan.FromSeconds(5), profile.Duration);
    }

    [Theory]
    [InlineData("--Load:Tenants=0")]
    [InlineData("--Load:LargeShare=1.5")]
    [InlineData("--Load:Label=production")]
    [InlineData("--Load:GroupsPerUser=99")]
    [InlineData("--Load:Duration=00:00:00")]
    public void A_profile_that_makes_no_sense_is_refused(string argument)
    {
        Assert.Throws<ArgumentException>(() => LoadProfile.Read(LoadProfile.Ci, argument));
    }

    [Fact]
    public void An_unknown_profile_is_refused_by_name()
    {
        var failure = Assert.Throws<ArgumentException>(() => LoadProfile.Read("nope"));

        Assert.Contains("nope", failure.Message, StringComparison.Ordinal);
    }

    private static string PayloadOf(InstancePlan plan, LoadProfile profile) =>
        (string)Payloads.Variables(plan, profile)[LoadProcesses.Variables.Payload]!;

    private static void AssertSize(JsonObject variables, int expected)
    {
        var serialized = variables[LoadProcesses.Variables.Payload]!.ToJsonString().Length;

        Assert.InRange(serialized, expected * (1 - SizeTolerance), expected * (1 + SizeTolerance));
    }
}
