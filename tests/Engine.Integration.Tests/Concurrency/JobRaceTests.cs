using Engine.Core.Execution;
using Engine.Integration.Tests.Infrastructure;
using Engine.Runtime.History;
using Engine.Runtime.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Concurrency;

/// <summary>Several workers and dispatchers on one database, on the real clock.</summary>
public class JobRaceTests(PostgresFixture fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<RuntimeHarness> HarnessAsync(string body)
    {
        var h = await RuntimeHarness.CreateAsync(fixture, realTime: true);
        await h.DeployAsync(body);
        return h;
    }

    // Rounds of each executor at once, until no job of an instance is left. Bounded well under the 60 s lease: a job
    // that stayed leased after its command (one not consumed with its commit) fails the test instead of waiting out
    // the lease, and so does a hang.
    private static Task RunUntilNoJobsAsync(RuntimeHarness h, IEnumerable<JobExecutor> executors) =>
        Task.WhenAll(executors.Select(executor => Task.Run(async () =>
        {
            while (await h.ScalarAsync<long>("SELECT count(*) FROM job WHERE kind <> 'TimerStart'") > 0)
            {
                await executor.RunOnceAsync(Ct);
            }
        }, Ct))).WaitAsync(TimeSpan.FromSeconds(30), Ct);

    private static JobExecutor[] Workers(RuntimeHarness h, int count) =>
        [.. Enumerable.Range(1, count).Select(i => h.NewExecutor($"w{i}"))];

    [Fact]
    public async Task Four_executors_run_every_job_exactly_once()
    {
        await using var h = await HarnessAsync(Processes.ServiceThenTask());
        await h.StartManyAsync(200);

        await RunUntilNoJobsAsync(h, Workers(h, 4));

        Assert.Equal(200, h.Handler.Calls.Count);
        Assert.Equal(200, h.Handler.Calls.Select(call => call.JobId).Distinct().Count());
        Assert.Equal(200, await h.ScalarAsync<long>("SELECT count(*) FROM user_task WHERE element_id = 'after'"));
        Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM job"));
        await ConsistencyChecker.AssertAsync(h);
    }

    [Fact]
    public async Task Timer_storm_fires_every_timer_once()
    {
        await using var h = await HarnessAsync(Processes.Timer);
        await h.StartManyAsync(300);
        // Due long ago, as after an outage.
        await h.ScalarAsync<int>("UPDATE job SET due_at = due_at - interval '1 day'; SELECT 1");

        await RunUntilNoJobsAsync(h, Workers(h, 4));

        Assert.Equal(300, await h.ScalarAsync<long>("SELECT count(*) FROM instance_summary WHERE status = 'Completed'"));
        Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM process_instance"));
        await ConsistencyChecker.AssertAsync(h);
    }

    // The way the hosts run: two workers that acquire continuously (P12), two dispatcher loops, and a client that
    // completes the tasks the service tasks lead to, all at once.
    [Fact]
    public async Task Two_dispatchers_and_two_executors_keep_history_consistent()
    {
        await using var h = await HarnessAsync(Processes.ServiceThenTask());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var dispatchers = Enumerable.Range(0, 2)
            .Select(_ => ActivatorUtilities.CreateInstance<OutboxDispatcherService>(h.Services))
            .ToList();
        foreach (var dispatcher in dispatchers)
        {
            await dispatcher.StartAsync(Ct);
        }

        var workers = Workers(h, 2).Select(worker => worker.RunAsync(stop.Token)).ToList();
        var starting = Task.Run(() => h.StartManyAsync(100), Ct);

        var completed = 0;
        await Eventually.AssertAsync(
            async () =>
            {
                foreach (var task in await h.TasksAsync())
                {
                    await h.Engine.CompleteUserTaskAsync(Tenant, task.Id, null, "user", ct: Ct);
                    completed++;
                }

                return completed == 100;
            },
            TimeSpan.FromSeconds(60));
        await starting;

        await stop.CancelAsync();
        foreach (var worker in workers)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker);
        }

        foreach (var dispatcher in dispatchers)
        {
            await dispatcher.StopAsync(Ct);
            dispatcher.Dispose();
        }

        Assert.Equal(100, await h.ScalarAsync<long>("SELECT count(*) FROM instance_summary WHERE status = 'Completed'"));
        Assert.Equal(100, h.Handler.Calls.Select(call => call.JobId).Distinct().Count());
        Assert.Equal(100, h.Handler.Calls.Count);
        await ConsistencyChecker.AssertAsync(h);
        Assert.Equal(0, await h.ScalarAsync<long>("SELECT count(*) FROM outbox"));
    }

    // Leases that run out under load (P13): each round takes far more jobs than it runs at once, and every other job's
    // first attempt stalls past the handler timeout without watching its token. Jobs waiting for a slot lose their
    // lease to another worker; whoever holds the lease decides each job, once.
    [Fact]
    public async Task Short_leases_and_stalling_handlers_still_end_each_job_in_one_outcome()
    {
        var h = await RuntimeHarness.CreateAsync(
            fixture,
            services => services.Configure<JobExecutorOptions>(options =>
            {
                options.LeaseDuration = TimeSpan.FromSeconds(2);
                options.HandlerTimeout = TimeSpan.FromSeconds(1);
                options.ShutdownGrace = TimeSpan.FromMilliseconds(500);
                options.BatchSize = 16;
                options.MaxConcurrency = 2;
                options.RetryBackoffBase = TimeSpan.FromMilliseconds(1);
            }),
            realTime: true);
        await using var _ = h;
        await h.DeployAsync(Processes.ServiceThenTask(retries: 100));
        var ids = await h.StartManyAsync(40);
        var stalling = ids.Where((_, i) => i % 2 == 0).ToHashSet();
        var seen = new System.Collections.Concurrent.ConcurrentDictionary<Guid, bool>();
        h.Handler.Behavior = async (context, _) =>
        {
            if (seen.TryAdd(context.JobId, true) && stalling.Contains(context.InstanceId))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1800), Ct);   // deaf to the handler's own token
            }

            return null;
        };

        await RunUntilNoJobsAsync(h, Workers(h, 3));

        // M14: what is certain, whatever the speed of the machine: each stalling first attempt (1.8 s, deaf to its
        // token) outlives its 1 s timeout by a wide margin and is abandoned, once (N3). Whether a lease also lapses depends on timing; the
        // fence itself is pinned deterministically by the late-completion and late-failure tests of JobExecutorTests.
        Assert.Equal(stalling.Count, h.Logs.Named("JobHandlerAbandoned").Count);
        foreach (var id in ids)
        {
            Assert.Empty(await h.IncidentsAsync(id));
            Assert.Equal(["after"], (await h.TasksAsync(id)).Select(task => task.ElementId));
            Assert.Equal(2, await h.VersionAsync(id));
        }

        await ConsistencyChecker.AssertAsync(h);
    }

    // Service tasks whose handlers fail now and then, under four workers: each job ends in exactly one outcome, a
    // completion or a JobFailed incident, never both and never twice.
    [Fact]
    public async Task Failing_handlers_end_each_job_in_one_outcome()
    {
        var h = await RuntimeHarness.CreateAsync(
            fixture,
            services => services.Configure<JobExecutorOptions>(options => options.RetryBackoffBase = TimeSpan.FromMilliseconds(1)),
            realTime: true);
        await using var _ = h;
        await h.DeployAsync(Processes.ServiceThenTask(retries: 2));
        var ids = await h.StartManyAsync(100);
        // Every third instance fails both of its attempts; the others fail their first one only.
        var doomed = ids.Where((_, i) => i % 3 == 0).ToHashSet();
        h.Handler.Behavior = (context, _) => context.Attempt == 1 || doomed.Contains(context.InstanceId)
            ? throw new InvalidOperationException("flaky")
            : Task.FromResult<System.Text.Json.Nodes.JsonObject?>(null);

        await RunUntilNoJobsAsync(h, Workers(h, 4));

        foreach (var id in ids)
        {
            var incidents = await h.IncidentsAsync(id);
            var tasks = (await h.TasksAsync(id)).Select(task => task.ElementId).ToList();
            if (doomed.Contains(id))
            {
                Assert.Equal("JobFailed", Assert.Single(incidents).Code);
                Assert.Empty(tasks);
            }
            else
            {
                Assert.Empty(incidents);
                Assert.Equal(["after"], tasks);
            }
        }

        Assert.Equal(200, h.Handler.Calls.Count);
        await ConsistencyChecker.AssertAsync(h);
    }
}
