using System.Text.RegularExpressions;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Engine.LoadTests;
using Engine.LoadTests.Database;
using Engine.LoadTests.Hosting;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Results;
using Engine.LoadTests.Running;
using Engine.LoadTests.Seeding;
using Engine.LoadTests.Workloads;
using Engine.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Engine.Integration.Tests.Load;

// A whole run, small: the tool against a LoadHost on the test database, in real time. Both tests read one run (it takes half a minute).
public sealed partial class MiniRunTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    private const string RunId = "mini";

    // Warm-up longer than the timer of the timer route (PT2S), so that the window sees the steady mix.
    private static readonly string[] ProfileArguments =
    [
        "--Load:ActiveInstances=400",
        "--Load:CommandsPerSecond=40",
        "--Load:WarmUp=00:00:05",
        "--Load:Duration=00:00:10",
        "--Load:TimelineInterval=00:00:02",
    ];

    private static readonly object Gate = new();
    private static Task<Run>? s_run;

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+\.[A-Za-z0-9_-]+", RegexOptions.CultureInvariant)]
    private static partial Regex Jwt();

    private sealed record Run(
        RunOutcome Outcome, string Console, string ResultJson, string Report, string Key, string? Password, string ConnectionString, bool StatementsInstalled);

    private Task<Run> RunOnceAsync()
    {
        lock (Gate)
        {
            return s_run ??= ExecuteAsync();
        }
    }

    private async Task<Run> ExecuteAsync()
    {
        await using var bench = await LoadBench.StartAsync(Database, ProfileArguments, Ct);
        var installed = await TryInstallStatementsAsync();
        var console = new StringWriter();

        var outcome = await RunOrchestrator.RunAsync(bench.Inputs(Database, ProfileArguments, RunId), console, Ct);
        Assert.True(outcome.Directory.Length > 0, $"The run was refused before its first request: {console}");

        await bench.Host.StopAsync(Ct);
        return new Run(
            outcome,
            console.ToString(),
            await File.ReadAllTextAsync(Path.Combine(outcome.Directory, ResultFile.ResultName + ".json"), Ct),
            await File.ReadAllTextAsync(Path.Combine(outcome.Directory, ResultFile.ReportName + ".md"), Ct),
            bench.Key,
            new NpgsqlConnectionStringBuilder(Database.ConnectionString).Password,
            Database.ConnectionString,
            installed);
    }

    // The load server preloads the library; a server with default settings does not, and then the statements are not measured.
    private async Task<bool> TryInstallStatementsAsync()
    {
        try
        {
            await using var command = Db.CreateCommand("CREATE EXTENSION IF NOT EXISTS pg_stat_statements");
            await command.ExecuteNonQueryAsync(Ct);
            return true;
        }
        catch (PostgresException)
        {
            return false;
        }
    }

    [Fact]
    public async Task A_small_run_is_valid_and_has_the_mix()
    {
        var run = await RunOnceAsync();

        var result = Assert.Single(run.Outcome.Results);
        Assert.True(run.Outcome.ExitCode is 0 or 1, $"The run was refused or invalid: {run.Console}");
        Assert.Empty(result.Problems);
        Assert.Empty(Validity.CheckMix(result.MeasuredMix));
        Assert.Equal(6, result.Verdicts.Count);
        Assert.True(result.Verdicts.Single(verdict => verdict.Name == Verdicts.Failures).Pass, run.Console);
        var rows = result.Verdicts.Single(verdict => verdict.Name == Verdicts.RowsPerCommand);
        Assert.True(rows.Pass, $"{rows.Value} rows per command; the limit is {SpecTargets.MaxRowsPerStep}.");
        Assert.True(rows.Value > 1, "The statistics of the partitions were not summed (J4).");
        Assert.True(result.Client.All(action => action.Dropped == 0 && action.Starved == 0 && action.Abandoned == 0));

        // The feed gives every task to one user once: the API never has to refuse a claim or a completion (a double claim must not hide).
        Assert.All(result.Client, action => Assert.Equal(0, action.Refused));
        Assert.All(result.Client, action => Assert.Equal(action.Sent, action.Ok + action.Refused + action.Failed + action.Starved + action.Skipped + action.Abandoned));
        Assert.Equal(0, result.Feed.EndedReadsAsked);

        // One span: the clock, the nodes' counters and the rate verdict cover the window, which is the driver's window and not a moment more.
        Assert.InRange(result.Window.TotalSeconds, 10 - 0.5, 10 + 1.5);
        var applied = Engine.LoadTests.Results.HostNumbers.Applied(result.Hosts);
        // The workers apply their share in batches, one per poll: each edge of a 10 s window can fall next to a batch, which is about
        // 1 % of the commands here (and 0.02 % of a 10-minute run). The rate verdict of a real run keeps RateFloor.
        var pollSlack = 2 * Engine.LoadTests.Workloads.Workload.RatesFor(result.Settings).ExpectedTimerJob
            * new Engine.Runtime.Jobs.JobExecutorOptions().PollInterval.TotalSeconds / result.Window.TotalSeconds;
        Assert.InRange(applied / result.Window.TotalSeconds, (40 * RunRules.RateFloor) - pollSlack, 40 * 1.1);

        // The database is divided by the commands of its own, longer, span (it waits for the statistics): more than the window's, by about the settle time.
        Assert.InRange(result.Database.Commands - applied, 1, (RunOrchestrator.StatsSettle.TotalSeconds + 1) * 40);
        Assert.InRange(result.ActiveBefore, 400 * (1 - RunRules.PopulationDrift), 400 * (1 + RunRules.PopulationDrift));
    }

    [Fact]
    public async Task A_small_run_reads_the_instruments_it_names_and_only_the_engines_pool()
    {
        var run = await RunOnceAsync();

        var host = Assert.Single(Assert.Single(run.Outcome.Results).Hosts);
        var emitted = host.Counters.Select(counter => counter.Instrument)
            .Concat(host.Histograms.Select(histogram => histogram.Instrument))
            .Concat(host.Gauges.Select(gauge => gauge.Instrument))
            .ToHashSet();
        foreach (var name in new[]
        {
            InstrumentNames.Commands, InstrumentNames.CommandDuration, InstrumentNames.JobsAcquired, InstrumentNames.JobDelay,
            InstrumentNames.OutboxDispatched, InstrumentNames.HttpRequestDuration, InstrumentNames.DbOperationDuration, InstrumentNames.HandlerLag,
        })
        {
            Assert.True(emitted.Contains(name), $"The node did not emit {name}; the instruments it emitted: {string.Join(", ", emitted.Order())}");
        }

        // Npgsql tags every measurement with its data source: the engine's is "engine", the test's own is named by its connection string (J17).
        var pools = host.Histograms.Select(histogram => histogram.Tags.GetValueOrDefault(InstrumentNames.Tags.PoolName)).OfType<string>().Distinct();
        Assert.Equal([InstrumentNames.EnginePool], pools);
        Assert.Contains(host.Histograms, histogram => histogram.Instrument == InstrumentNames.HandlerLag && histogram.Tags.ContainsKey(InstrumentNames.Tags.Tenant));
    }

    [Fact]
    public async Task A_small_run_counts_the_ended_instances_in_the_partitioned_summary()
    {
        var run = await RunOnceAsync();

        var result = Assert.Single(run.Outcome.Results);
        var summary = result.Database.Tables.Single(table => table.Name == StatSql.InstanceSummaryTable);
        var ended = result.Client.Where(action => action.Name is Workload.Names.CompleteGroup or Workload.Names.Cancel).Sum(action => action.Ok);

        // J4: the rows are in the partitions, and are summed under the table. The window of the nodes and of the generator differ by a moment.
        Assert.True(ended > 0);
        Assert.InRange(summary.Inserts, ended * 0.8, ended * 1.2);
        if (run.StatementsInstalled && result.Database.Statements is not null)
        {
            Assert.True(result.Database.StatementsPerCommand > 0);
            Assert.True(result.Database.ResetStatementsPerCommand > 0, "The list of Npgsql's reset statements matches no row (J10).");
        }
    }

    [Fact]
    public async Task A_run_writes_no_secret()
    {
        var run = await RunOnceAsync();

        foreach (var (name, text) in new[] { ("result", run.ResultJson), ("report", run.Report), ("console", run.Console) })
        {
            Assert.DoesNotContain(run.Key, text, StringComparison.Ordinal);
            // With pgpass the connection string holds no password; the "Password" check below still covers the key word.
            if (run.Password is not null)
            {
                Assert.DoesNotContain(run.Password, text, StringComparison.Ordinal);
            }
            Assert.DoesNotContain(run.ConnectionString, text, StringComparison.Ordinal);
            Assert.DoesNotContain("Password", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Username=", text, StringComparison.OrdinalIgnoreCase);
            Assert.False(Jwt().IsMatch(text), $"The {name} holds a token.");
        }

        var settings = Assert.Single(run.Outcome.Results).Environment.PostgresSettings;
        Assert.DoesNotContain(settings.Keys, name => name.Contains("password", StringComparison.OrdinalIgnoreCase));
    }
}
