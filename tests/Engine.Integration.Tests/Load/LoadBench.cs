using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Engine.LoadTests.Client;
using Engine.LoadTests.Database;
using Engine.LoadTests.Hosting;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Results;
using Engine.LoadTests.Running;
using Engine.LoadTests.Seeding;
using Engine.Runtime;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Engine.Integration.Tests.Load;

/// <summary>
/// A load node (api and worker) on a test database, with a small dataset seeded by the real seeder and its dataset file in a temporary
/// artifacts directory: what a run of the tool needs, in this process.
/// </summary>
internal sealed class LoadBench : IAsyncDisposable
{
    public const string DatasetName = "engine_load_mini";

    private LoadBench(WebApplication host, string key, string artifacts, DatasetInfo info)
    {
        Host = host;
        Node = new Uri(host.Urls.First());
        Key = key;
        Artifacts = artifacts;
        Info = info;
    }

    public WebApplication Host { get; }

    public Uri Node { get; }

    public string Key { get; }

    public string Artifacts { get; }

    public DatasetInfo Info { get; }

    /// <param name="hostArguments">Arguments of the node after the test settings, such as a handler mode.</param>
    public static async Task<LoadBench> StartAsync(TestDatabase database, string[] profileArguments, CancellationToken ct, params string[] hostArguments)
    {
        var key = LoadTokens.NewKeyText();
        var profile = LoadProfile.Read(LoadProfile.Ci, profileArguments);
        var host = LoadHost.Build(
            [
                .. EngineApiFactory.ToArguments(EngineApiFactory.HostSettings(Durable(database.HostConnectionString), "api,worker")),
                "--urls=http://127.0.0.1:0",
                $"--{LoadTokens.KeyConfigurationKey}={key}",
                .. hostArguments,
            ],
            requireLoadDatabase: false);
        var artifacts = Directory.CreateTempSubdirectory("load-bench-").FullName;
        try
        {
            await host.StartAsync(ct);

            // The same seeder the real seed uses, so a wrong route or a missing variable in the seed fails here.
            var seeder = new Seeder(host.Services.GetRequiredService<IProcessEngine>(), new Population(profile), profile);
            await seeder.DeployAsync(ct);
            var info = await seeder.SeedAsync(parallelism: 4, "mini", progress: null, ct);
            var reader = new DatasetReader(database.DataSource);
            await Eventually.AssertAsync(async () => await reader.OutboxPendingAsync(ct) == 0, TimeSpan.FromSeconds(30));
            await DatasetFile.WriteAsync(artifacts, DatasetName, info, ct);
            return new LoadBench(host, key, artifacts, info);
        }
        catch
        {
            await host.DisposeAsync();
            Directory.Delete(artifacts, recursive: true);
            throw;
        }
    }

    /// <summary>The inputs of a baseline run against this node, whose metrics are read from <paramref name="hostNodes"/> (this node when empty).</summary>
    public RunInputs Inputs(TestDatabase database, string[] profileArguments, string runId, params Uri[] hostNodes) =>
        new(
            Durable(database.ConnectionString), Artifacts, "mini", ScenarioCatalog.Baseline, LoadProfile.Ci, profileArguments, [Node],
            hostNodes.Length == 0 ? [Node] : hostNodes, LoadTokens.FromKeyText(Key), Validity.ThrowAwayServer, "1 node, api and worker", runId)
        {
            RequireLoadDatabase = false,
            DatasetName = DatasetName,

            // The nodes, the generator and the test run in one Debug process here: the lag limit of a separate Release process is for a real run.
            SendLagLimit = TimeSpan.FromMilliseconds(100),
        };

    /// <summary>What this node says it runs with, as its metrics route reports it.</summary>
    public async Task<NodeInfo> NodeInfoAsync(CancellationToken ct)
    {
        using var client = new HostMetricsClient([Node]);
        return (await client.SnapshotsAsync(ct))[0].Node!;
    }

    // The test server's connections may turn synchronous_commit off (ENGINE_TEST_POSTGRES); a run is valid only with the server's
    // durability on (K108), and its result records the settings the run's own connection sees. Node and run connect without the options.
    private static string Durable(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Options = null }.ConnectionString;

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        Directory.Delete(Artifacts, recursive: true);
    }
}
