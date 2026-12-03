using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Engine.Api.Auth;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Engine.LoadTests.Hosting;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Processes;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Results;
using Engine.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Load;

public sealed class LoadHostTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    private const string Loopback = "http://127.0.0.1:0";
    private const string Tenant = "t01";
    private static readonly TimeSpan TokenLifetime = TimeSpan.FromMinutes(5);

    private static readonly LoadUser Alice = new(Tenant, "u0001", ["g01"]);

    private static string NewKey() => LoadTokens.NewKeyText();

    // The test database's name is the fixture's, outside the load prefix, hence requireLoadDatabase: false.
    private WebApplication BuildHost(string key, string roles = "api,worker", params string[] extra) => LoadHost.Build(
        [
            .. EngineApiFactory.ToArguments(EngineApiFactory.HostSettings(Database.HostConnectionString, roles)),
            $"--urls={Loopback}",
            $"--{LoadTokens.KeyConfigurationKey}={key}",
            .. extra,
        ],
        requireLoadDatabase: false);

    private static HttpClient ClientFor(WebApplication host, string token)
    {
        var client = new HttpClient { BaseAddress = new Uri(host.Urls.First()) };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    [Fact]
    public async Task Load_host_accepts_a_load_token_and_runs_the_load_handler()
    {
        var key = NewKey();
        var tokens = LoadTokens.FromKeyText(key);
        await using var host = BuildHost(key);
        await host.StartAsync(Ct);

        using (var client = ClientFor(host, tokens.Issue(Alice, [EngineRoles.Service], TokenLifetime)))
        {
            var response = await client.GetAsync("/me", Ct);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
            Assert.Equal(Tenant, body.RootElement.GetProperty("tenantId").GetString());
            Assert.Equal(Alice.UserId, body.RootElement.GetProperty("userId").GetString());
        }

        using (var stranger = ClientFor(host, LoadTokens.FromKeyText(NewKey()).Issue(Alice, [EngineRoles.Service], TokenLifetime)))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await stranger.GetAsync("/me", Ct)).StatusCode);
        }

        var profile = LoadProfile.Read(LoadProfile.Ci);
        var engine = host.Services.GetRequiredService<IProcessEngine>();
        Assert.True((await engine.DeployAsync(Tenant, LoadProcesses.MainXml, Ct)).Success);
        var plan = new Population(profile).PlanFor(0) with { Route = LoadProcesses.Routes.Service, AtApprove = false };
        var started = await engine.StartAsync(Tenant, LoadProcesses.MainKey, Payloads.Variables(plan, profile), ct: Ct);
        var review = await ScalarAsync<Guid>(
            "SELECT id FROM user_task WHERE instance_id = @id AND element_id = @e", new { id = started.InstanceId, e = LoadProcesses.Review });

        await engine.CompleteUserTaskAsync(Tenant, review, variables: null, plan.Owner.UserId, ct: Ct);

        await Eventually.AssertAsync(async () => await ScalarAsync<long>(
            "SELECT count(*) FROM user_task WHERE instance_id = @id AND element_id = @e",
            new { id = started.InstanceId, e = LoadProcesses.Approve }) == 1);
        Assert.Equal(0, await ScalarAsync<long>("SELECT count(*) FROM incident"));
        await host.StopAsync(Ct);
    }

    [Theory]
    [InlineData("http://0.0.0.0:5080")]
    [InlineData("http://*:5080")]
    [InlineData("http://+:5080")]
    [InlineData("http://127.0.0.1:5080;http://10.1.2.3:5081")]
    public void Load_host_refuses_a_non_loopback_address(string urls)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => LoadHost.Build(
            [$"--urls={urls}", $"--{LoadTokens.KeyConfigurationKey}={NewKey()}"], requireLoadDatabase: false));

        Assert.Contains("loopback", failure.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_host_refuses_a_database_outside_the_load_prefix_before_it_builds()
    {
        var failure = Assert.Throws<InvalidOperationException>(() => LoadHost.Build(
            [
                "--Engine:ConnectionString=Host=127.0.0.1;Port=55432;Database=engine;Username=postgres;Password=s3cret-value-xyz",
                $"--{LoadTokens.KeyConfigurationKey}={NewKey()}",
            ]));

        Assert.DoesNotContain("s3cret-value-xyz", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Missing_signing_key_names_the_setting_only()
    {
        var failure = Assert.Throws<InvalidOperationException>(() => LoadHost.Build(["--urls=" + Loopback], requireLoadDatabase: false));

        Assert.Contains(LoadTokens.KeyConfigurationKey, failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not base64 at all !!")]
    [InlineData("AAAA")]
    public void An_unusable_signing_key_is_refused_without_echoing_it(string key)
    {
        var failure = Assert.Throws<InvalidOperationException>(() => LoadTokens.FromKeyText(key));

        Assert.DoesNotContain(key, failure.Message, StringComparison.Ordinal);
        Assert.Contains(LoadTokens.KeyConfigurationKey, failure.Message, StringComparison.Ordinal);
    }

    // The telemetry scenario: the load host applies a parent-based ratio sampler when it is told one (Task 2).
    [Fact]
    public async Task A_trace_sample_ratio_of_zero_records_no_root_activity_where_the_host_default_records_it()
    {
        // An exporter must be configured for the tracer provider to exist; nothing listens at the address, which is no failure of the host.
        await using var host = BuildHost(NewKey(), "api", "--Telemetry:OtlpEndpoint=http://127.0.0.1:1", $"--{SettingKeys.TraceSampleRatio}=0");
        await host.StartAsync(Ct);

        using var source = new System.Diagnostics.ActivitySource(Engine.Runtime.Telemetry.EngineTelemetry.ActivitySourceName);
        using var activity = source.StartActivity("probe");

        // The host's own sampler would record every root activity.
        Assert.False(activity is { IsAllDataRequested: true });
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_nodes_metrics_hold_its_own_commands_and_not_those_of_another_node_in_the_process()
    {
        var key = NewKey();
        await using var busy = BuildHost(key, "api");
        await using var idle = BuildHost(key, "api");
        await busy.StartAsync(Ct);
        await idle.StartAsync(Ct);
        var profile = LoadProfile.Read(LoadProfile.Ci);
        var engine = busy.Services.GetRequiredService<IProcessEngine>();
        Assert.True((await engine.DeployAsync(Tenant, LoadProcesses.MainXml, Ct)).Success);

        await engine.StartAsync(Tenant, LoadProcesses.MainKey, Payloads.Variables(new Population(profile).PlanFor(0), profile), ct: Ct);

        var own = busy.Services.GetRequiredService<HostMetrics>().Snapshot();
        var other = idle.Services.GetRequiredService<HostMetrics>().Snapshot();
        Assert.Equal(1, HostNumbers.Applied([own]));
        Assert.Equal(0, HostNumbers.Applied([other]));
        await busy.StopAsync(Ct);
        await idle.StopAsync(Ct);
    }

    [Fact]
    public async Task A_token_carries_the_claims_the_host_reads()
    {
        var key = NewKey();
        var token = LoadTokens.FromKeyText(key).Issue(Alice, [EngineRoles.Admin, EngineRoles.Deployer], TokenLifetime);
        await using var host = BuildHost(key, roles: "api");
        await host.StartAsync(Ct);
        using var client = ClientFor(host, token);

        var response = await client.GetAsync("/me", Ct);

        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        Assert.Equal(["g01"], body.RootElement.GetProperty("groups").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(
            [EngineRoles.Admin, EngineRoles.Deployer],
            body.RootElement.GetProperty("roles").EnumerateArray().Select(item => item.GetString()));
        await host.StopAsync(Ct);
    }
}
