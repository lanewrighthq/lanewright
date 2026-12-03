using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Jobs;

namespace Engine.Integration.Tests.Persistence;

public class JobStoreTests(PostgresFixture fixture) : DatabaseTest(fixture)
{
    private static readonly DateTimeOffset T0 = RuntimeHarness.StartTime;

    private static readonly TimeSpan Lease = TimeSpan.FromSeconds(60);

    private JobStore? _store;

    private JobStore Store => _store ??= new JobStore(Db);

    private async Task<Guid> InsertAsync(DateTimeOffset dueAt, string tenant = "t1", int retries = 3)
    {
        var id = Guid.NewGuid();
        await ScalarAsync<int>(
            """
            INSERT INTO job (tenant_id, id, kind, instance_id, element_id, handler_type, due_at, retries)
            VALUES (@tenant, @id, 'Service', @instanceId, 'svc', 'send-email', @dueAt, @retries)
            """,
            new { tenant, id, instanceId = Guid.NewGuid(), dueAt, retries });
        return id;
    }

    private Task<IReadOnlyList<AcquiredJob>> AcquireAsync(string worker, DateTimeOffset now, int limit = 10) =>
        Store.AcquireAsync(worker, now, Lease, limit, Ct);

    private async Task<Row> RowAsync(Guid id) => Assert.Single(await QueryAsync<Row>(
        """
        SELECT due_at AS DueAt, retries AS Retries, attempts AS Attempts, locked_by AS LockedBy, locked_until AS LockedUntil
        FROM job WHERE id = @id
        """,
        new { id }));

    [Fact]
    public async Task Acquire_takes_due_unlocked_jobs_oldest_first_and_leases_them()
    {
        var b = await InsertAsync(T0.AddSeconds(-1));
        var a = await InsertAsync(T0.AddSeconds(-2));
        var c = await InsertAsync(T0.AddHours(1));

        var acquired = await AcquireAsync("w1", T0);

        Assert.Equal([a, b], acquired.Select(job => job.Id));
        var first = acquired[0];
        Assert.Equal(
            ("t1", StoredJobKind.Service, "svc", "send-email", T0.AddSeconds(-2), 3, 0, T0 + Lease),
            (first.TenantId, first.Kind, first.ElementId, first.HandlerType, first.DueAt, first.Retries, first.Attempts, first.LockedUntil));
        Assert.NotNull(first.InstanceId);
        Assert.Null(first.DefinitionId);
        Assert.Null(first.Payload);
        Assert.Equal(new Row(T0.AddSeconds(-2), 3, 0, "w1", T0 + Lease), await RowAsync(a));
        Assert.Equal(new Row(T0.AddHours(1), 3, 0, null, null), await RowAsync(c));
    }

    [Fact]
    public async Task Acquire_takes_at_most_the_limit()
    {
        for (var i = 0; i < 5; i++)
        {
            await InsertAsync(T0.AddSeconds(-i));
        }

        Assert.Equal(3, (await AcquireAsync("w1", T0, limit: 3)).Count);
        Assert.Equal(2, (await AcquireAsync("w2", T0, limit: 3)).Count);
    }

    [Fact]
    public async Task Leased_job_is_not_acquired_again_until_the_lease_expires()
    {
        var id = await InsertAsync(T0);
        await AcquireAsync("w1", T0);

        Assert.Empty(await AcquireAsync("w2", T0.AddSeconds(59)));

        var again = Assert.Single(await AcquireAsync("w2", T0.AddSeconds(60)));
        Assert.Equal((id, T0.AddSeconds(120)), (again.Id, again.LockedUntil));
    }

    [Fact]
    public async Task Concurrent_acquires_never_return_the_same_job()
    {
        for (var i = 0; i < 100; i++)
        {
            await InsertAsync(T0.AddMilliseconds(-i));
        }

        var rounds = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(i => Task.Run(() => AcquireAsync($"w{i}", T0, limit: 20), Ct)));

        var ids = rounds.SelectMany(round => round.Select(job => job.Id)).ToList();
        Assert.Equal(100, ids.Count);
        Assert.Equal(100, ids.Distinct().Count());
    }

    [Fact]
    public async Task Reschedule_is_fenced_by_the_lease()
    {
        var id = await InsertAsync(T0);
        var byW1 = Assert.Single(await AcquireAsync("w1", T0));
        var byW2 = Assert.Single(await AcquireAsync("w2", T0.AddSeconds(61)));

        Assert.False(await Store.RescheduleAsync(byW1, T0.AddMinutes(1), consumeRetry: true, Ct));
        Assert.Equal(new Row(T0, 3, 0, "w2", T0.AddSeconds(121)), await RowAsync(id));

        Assert.True(await Store.RescheduleAsync(byW2, T0.AddMinutes(5), consumeRetry: true, Ct));
        Assert.Equal(new Row(T0.AddMinutes(5), 2, 1, null, null), await RowAsync(id));
    }

    [Fact]
    public async Task Reschedule_by_the_same_worker_after_a_new_lease_is_fenced_too()
    {
        await InsertAsync(T0);
        var first = Assert.Single(await AcquireAsync("w1", T0));
        Assert.Single(await AcquireAsync("w1", T0.AddSeconds(61)));

        Assert.False(await Store.RescheduleAsync(first, T0.AddMinutes(1), consumeRetry: false, Ct));
    }

    [Fact]
    public async Task Reschedule_without_consuming_keeps_the_retries()
    {
        var id = await InsertAsync(T0);
        var job = Assert.Single(await AcquireAsync("w1", T0));

        Assert.True(await Store.RescheduleAsync(job, T0.AddSeconds(10), consumeRetry: false, Ct));

        Assert.Equal(new Row(T0.AddSeconds(10), 3, 1, null, null), await RowAsync(id));
    }

    [Fact]
    public async Task Reschedule_of_a_job_that_is_gone_is_false()
    {
        var id = await InsertAsync(T0);
        var job = Assert.Single(await AcquireAsync("w1", T0));
        await ScalarAsync<int>("DELETE FROM job WHERE id = @id RETURNING 1", new { id });

        Assert.False(await Store.RescheduleAsync(job, T0.AddSeconds(10), consumeRetry: false, Ct));
    }

    [Fact]
    public async Task Acquire_is_cross_tenant()
    {
        var one = await InsertAsync(T0, "t1");
        var two = await InsertAsync(T0.AddSeconds(-1), "t2");

        var acquired = await AcquireAsync("w1", T0);

        Assert.Equal([(two, "t2"), (one, "t1")], acquired.Select(job => (job.Id, job.TenantId)));
    }

    [Fact]
    public async Task Reschedule_is_tenant_scoped()
    {
        await InsertAsync(T0, "t1");
        var job = Assert.Single(await AcquireAsync("w1", T0));

        Assert.False(await Store.RescheduleAsync(job with { TenantId = "t2" }, T0.AddSeconds(10), consumeRetry: false, Ct));
    }

    [Fact]
    public async Task Acquire_reads_kind_owner_and_payload_of_every_kind()
    {
        var definitionId = Guid.NewGuid();
        await ScalarAsync<int>(
            """
            INSERT INTO job (tenant_id, id, kind, definition_id, element_id, due_at, retries, payload)
            VALUES ('t1', @id, 'TimerStart', @definitionId, 'ts', @at, 0, '{"cycle":"R/PT1H"}')
            """,
            new { id = Guid.NewGuid(), definitionId, at = T0 });

        var job = Assert.Single(await AcquireAsync("w1", T0));

        Assert.Equal((StoredJobKind.TimerStart, null, definitionId), (job.Kind, job.InstanceId, job.DefinitionId));
        Assert.Equal("""{"cycle": "R/PT1H"}""", job.Payload);
    }

    private sealed record Row(DateTimeOffset DueAt, int Retries, int Attempts, string? LockedBy, DateTimeOffset? LockedUntil);
}
