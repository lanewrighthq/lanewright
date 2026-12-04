using System.Diagnostics;
using System.Globalization;
using Engine.LoadTests.Database;
using Engine.LoadTests.Hosting;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Seeding;
using Engine.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Engine.LoadTests.Commands;

/// <summary>
/// Seeds an empty load database in process (K111), waits for the history to be dispatched, checks what the tables hold against
/// what was started, and writes the <see cref="DatasetInfo"/> file. <c>load.ps1 seed</c> vacuums and freezes the database after.
/// </summary>
internal static class SeedCommand
{
    // The drain fails only when the outbox stops shrinking: how long it takes depends on the dispatcher's rate on the server
    // (2 M starts left about 1 M rows after 10 minutes on the local Windows server, against none on the container).
    private static readonly TimeSpan OutboxStallTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan OutboxPollInterval = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan OutboxProgressInterval = TimeSpan.FromMinutes(1);

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        var settings = ToolSettings.From(args);
        var profile = LoadProfile.Read(settings.Required(ToolSettings.ProfileName), args);
        var connectionString = settings.Required(ToolSettings.ConnectionString);
        var artifacts = settings.Required(ToolSettings.ArtifactsDirectory);
        var commit = settings.Required(ToolSettings.Commit);

        // Before anything connects or is built.
        DatabaseGuard.Require(connectionString);
        var database = new NpgsqlConnectionStringBuilder(connectionString).Database!;

        // The seeding host is a worker only: its dispatcher drains the history, and no timer is due. Arguments after these replace them.
        string[] hostArgs =
        [
            SettingKeys.Argument(SettingKeys.RolesKey, SettingKeys.WorkerRole),
            SettingKeys.Argument(SettingKeys.Urls, "http://127.0.0.1:0"),
            SettingKeys.Argument(SettingKeys.LogFilePath, string.Empty),
            SettingKeys.Argument(SettingKeys.OtlpEndpoint, string.Empty),
            SettingKeys.Argument(SettingKeys.DefaultLogLevel, nameof(LogLevel.Warning)),
            SettingKeys.Argument(SettingKeys.MaxPoolSize, Seeder.PoolSizeFor(profile.SeedParallelism).ToString(CultureInfo.InvariantCulture)),
            .. args,
        ];
        await using var host = LoadHost.Build(hostArgs);
        await host.StartAsync(ct);

        await using var dataSource = StatsDataSource.Create(connectionString);
        var reader = new DatasetReader(dataSource);
        Seeder.RequireEmpty(await reader.CountsAsync(exact: true, ct));

        var seeder = new Seeder(host.Services.GetRequiredService<IProcessEngine>(), new Population(profile), profile);
        await seeder.DeployAsync(ct);

        var clock = Stopwatch.StartNew();
        var info = await seeder.SeedAsync(
            profile.SeedParallelism,
            commit,
            new Progress<long>(count => Console.WriteLine($"  started {count:N0} of {profile.ActiveInstances:N0} instances ({count / clock.Elapsed.TotalSeconds:N0}/s)")),
            ct);
        var seedSeconds = clock.Elapsed.TotalSeconds;

        clock.Restart();
        await WaitForOutboxAsync(reader, ct);
        var drainSeconds = clock.Elapsed.TotalSeconds;

        // Exact counts after the drain, whatever the profile says a run does: the seed is checked once, at its end.
        var problems = DatasetInfo.Check(info, profile, await reader.CountsAsync(exact: true, ct), info.SeededAt);
        if (problems.Count > 0)
        {
            // A failure of the seed, not a refusal of a rule: exit code 1.
            await Console.Error.WriteLineAsync($"The seed did not make the dataset of the profile '{profile.Name}': {string.Join(" ", problems)}");
            return LoadProgram.Failed;
        }

        await DatasetFile.WriteAsync(artifacts, database, info, ct);
        Console.WriteLine(
            $"Seeded {info.Instances:N0} instances ({info.AtReview:N0} at review, {info.AtApprove:N0} at approve) of profile '{profile.Name}' "
            + $"in {seedSeconds:N1} s = {info.Instances / seedSeconds:N0} starts/s (parallelism {profile.SeedParallelism}, pool {Seeder.PoolSizeFor(profile.SeedParallelism)}); "
            + $"the history drained {drainSeconds:N1} s after the last start.");
        await host.StopAsync(ct);
        return LoadProgram.Done;
    }

    private static async Task WaitForOutboxAsync(DatasetReader reader, CancellationToken ct)
    {
        var stalled = Stopwatch.StartNew();
        var progress = Stopwatch.StartNew();
        var lowest = long.MaxValue;
        var atLastReport = await reader.OutboxPendingAsync(ct);
        for (long pending; (pending = await reader.OutboxPendingAsync(ct)) > 0;)
        {
            if (pending < lowest)
            {
                lowest = pending;
                stalled.Restart();
            }
            else if (stalled.Elapsed > OutboxStallTimeout)
            {
                throw new InvalidOperationException(
                    $"The history stopped draining: {pending:N0} rows have waited in the outbox for {OutboxStallTimeout.TotalMinutes:0} minutes without a row leaving.");
            }

            if (progress.Elapsed >= OutboxProgressInterval)
            {
                Console.WriteLine($"  outbox {pending:N0} rows ({(atLastReport - pending) / progress.Elapsed.TotalSeconds:N0} rows/s dispatched)");
                atLastReport = pending;
                progress.Restart();
            }

            await Task.Delay(OutboxPollInterval, ct);
        }
    }
}
