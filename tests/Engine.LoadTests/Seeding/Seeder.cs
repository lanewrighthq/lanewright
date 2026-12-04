using Engine.Host;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Processes;
using Engine.LoadTests.Profiles;
using Engine.Runtime;
using Engine.Runtime.Jobs;

namespace Engine.LoadTests.Seeding;

/// <summary>
/// Fills a database through the engine's own start command (K111): no SQL and no knowledge of the state format, so a change of
/// the write path or of the state shows up in the next seed by itself. Half of the instances wait at <c>review</c> and half
/// at <c>approve</c> (K110), the distribution the mix keeps.
/// </summary>
internal sealed class Seeder(IProcessEngine engine, Population population, LoadProfile profile, TimeProvider? time = null)
{
    /// <summary>How often the progress is reported, in started instances.</summary>
    public const int ProgressEvery = 10_000;

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>
    /// The pool of the host that seeds: its own worker pool plus one connection for each start in flight, so that the seeding never
    /// waits for a connection (J13).
    /// </summary>
    public static int PoolSizeFor(int parallelism) => parallelism + PoolSizing.For(HostRoles.Worker, new JobExecutorOptions());

    /// <exception cref="InvalidOperationException">The database already holds instances.</exception>
    public static void RequireEmpty(DatasetCounts counts)
    {
        ArgumentNullException.ThrowIfNull(counts);

        if (counts.Instances > 0)
        {
            throw new InvalidOperationException(
                $"The database already holds {counts.Instances:N0} instances: a seed goes into an empty database (load.ps1 createdb).");
        }
    }

    /// <summary>Deploys both processes into every tenant.</summary>
    /// <exception cref="InvalidOperationException">A process does not deploy; the message lists the errors.</exception>
    public async Task DeployAsync(CancellationToken ct)
    {
        foreach (var tenant in population.Tenants)
        {
            foreach (var xml in new[] { LoadProcesses.MainXml, LoadProcesses.ParallelXml })
            {
                var result = await engine.DeployAsync(tenant, xml, ct);
                if (!result.Success)
                {
                    throw new InvalidOperationException(
                        $"A load process did not deploy into {tenant}: {string.Join("; ", result.Errors.Select(e => $"{e.ElementId} {e.Code} {e.Message}"))}");
                }
            }
        }
    }

    /// <summary>Starts <see cref="LoadProfile.ActiveInstances"/> instances, <paramref name="parallelism"/> at once.</summary>
    /// <param name="commit">The commit the tool was built from, kept in the dataset file.</param>
    /// <returns>What was started. The history is still being dispatched; the caller waits for the outbox before it trusts the tables.</returns>
    public async Task<DatasetInfo> SeedAsync(int parallelism, string commit, IProgress<long>? progress, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(parallelism, 1);
        ArgumentException.ThrowIfNullOrWhiteSpace(commit);

        long started = 0, atReview = 0, atApprove = 0;
        var options = new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct };
        await Parallel.ForEachAsync(Enumerable.Range(0, profile.ActiveInstances), options, async (index, token) =>
        {
            var plan = population.PlanFor(index);
            await engine.StartAsync(plan.Owner.Tenant, LoadProcesses.MainKey, Payloads.Variables(plan, profile), ct: token);
            if (plan.AtApprove)
            {
                Interlocked.Increment(ref atApprove);
            }
            else
            {
                Interlocked.Increment(ref atReview);
            }

            var count = Interlocked.Increment(ref started);
            if (count % ProgressEvery == 0)
            {
                progress?.Report(count);
            }
        });

        return new DatasetInfo(profile.Name, started, atReview, atApprove, _time.GetUtcNow(), commit, Used: false, profile.LargeShare, Population.Layout);
    }
}
