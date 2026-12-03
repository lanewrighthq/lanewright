using System.Text;
using Engine.Core.Execution;
using Npgsql;

namespace Engine.Integration.Tests.Infrastructure;

/// <summary>
/// Checks that the database tells one story: what every active instance's state says it waits for is exactly what
/// the side tables hold, nothing is left of an instance that has gone, and the history is complete. The last thing a
/// concurrency or crash test does.
/// </summary>
public static class ConsistencyChecker
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Dispatches what waits in the outbox, then checks every invariant; fails the test with every violation.</summary>
    public static async Task AssertAsync(RuntimeHarness harness)
    {
        ArgumentNullException.ThrowIfNull(harness);

        await harness.DispatchAsync();
        var db = harness.Db;
        var problems = new List<string>();

        var active = new Dictionary<(string Tenant, Guid Id), (long Version, InstanceState State)>();
        foreach (var (tenant, id, version, state) in await RowsAsync(
            db, "SELECT tenant_id, id, version, state FROM process_instance",
            r => (r.GetString(0), r.GetGuid(1), r.GetInt64(2), InstanceStateSerializer.Deserialize(r.GetFieldValue<byte[]>(3)))))
        {
            active[(tenant, id)] = (version, state);
        }

        var ended = (await RowsAsync(db, "SELECT tenant_id, id FROM instance_summary", r => (Tenant: r.GetString(0), Id: r.GetGuid(1))))
            .ToList();

        // 3. An instance is active or ended, not both.
        foreach (var key in ended.Where(active.ContainsKey))
        {
            problems.Add($"Instance {key.Id} ({key.Tenant}) is both in process_instance and in instance_summary.");
        }

        // 1 and 2. The rows of the side tables are exactly what the states wait for.
        var tasks = await SideRowsAsync(db, "SELECT tenant_id, id, instance_id FROM user_task");
        var jobs = await SideRowsAsync(db, "SELECT tenant_id, id, instance_id FROM job WHERE kind <> 'TimerStart'");
        var incidents = await SideRowsAsync(db, "SELECT tenant_id, id, instance_id FROM incident");
        foreach (var ((tenant, id), (_, state)) in active)
        {
            Compare(problems, "user_task", tenant, id, Expected(state.Tokens.Where(t => t.Wait == WaitKind.UserTask)), tasks);
            Compare(
                problems,
                "job",
                tenant,
                id,
                Expected(state.Tokens.Where(t => t.Wait is WaitKind.Job or WaitKind.Timer))
                    .Concat(state.Tokens.SelectMany(t => t.Boundaries).Select(b => b.JobId))
                    .ToHashSet(),
                jobs);
            Compare(problems, "incident", tenant, id, state.Incidents.Select(i => i.Id).ToHashSet(), incidents);
        }

        foreach (var (table, rows) in new[] { ("user_task", tasks), ("job", jobs), ("incident", incidents) })
        {
            foreach (var row in rows.Where(row => !active.ContainsKey((row.Tenant, row.InstanceId))))
            {
                problems.Add($"{table} row {row.Id} ({row.Tenant}) belongs to instance {row.InstanceId}, which is not active.");
            }
        }

        // 4. Nothing waits in the outbox, and every instance's history is whole and written once.
        foreach (var (kind, count) in await RowsAsync(
            db, "SELECT kind, count(*) FROM outbox GROUP BY kind", r => (r.GetString(0), r.GetInt64(1))))
        {
            problems.Add($"The outbox still holds {count} row(s) of kind '{kind}' after dispatching.");
        }

        var history = (await RowsAsync(
                db,
                "SELECT tenant_id, instance_id, instance_version, ordinal FROM history_event ORDER BY 1, 2, 3, 4",
                r => (Tenant: r.GetString(0), Id: r.GetGuid(1), Version: r.GetInt64(2), Ordinal: r.GetInt32(3))))
            .GroupBy(e => (e.Tenant, e.Id))
            .ToDictionary(g => g.Key, g => g.ToList());
        var instances = active.Keys.Select(key => (key.Tenant, key.Id)).Concat(ended).ToHashSet();
        foreach (var key in instances)
        {
            if (!history.TryGetValue(key, out var events))
            {
                problems.Add($"Instance {key.Id} ({key.Tenant}) has no history.");
                continue;
            }

            CheckHistory(problems, key, events.Select(e => (e.Version, e.Ordinal)).ToList(), active.TryGetValue(key, out var a) ? a.Version : null);
        }

        foreach (var key in history.Keys.Where(key => !instances.Contains((key.Tenant, key.Id))))
        {
            problems.Add($"History names instance {key.Id} ({key.Tenant}), which is neither active nor ended.");
        }

        if (problems.Count > 0)
        {
            var message = new StringBuilder($"The database is not consistent ({problems.Count} problem(s)):");
            foreach (var problem in problems.Take(50))
            {
                message.Append("\n- ").Append(problem);
            }

            Assert.Fail(message.ToString());
        }
    }

    private static HashSet<Guid> Expected(IEnumerable<Token> tokens) =>
        tokens.Select(t => t.WaitRefId).OfType<Guid>().ToHashSet();

    private static void Compare(
        List<string> problems, string table, string tenant, Guid instanceId, HashSet<Guid> expected, List<SideRow> rows)
    {
        var actual = rows.Where(r => r.Tenant == tenant && r.InstanceId == instanceId).Select(r => r.Id).ToList();
        foreach (var missing in expected.Except(actual))
        {
            problems.Add($"Instance {instanceId} ({tenant}) waits for {table} {missing}, which has no row.");
        }

        foreach (var extra in actual.Except(expected))
        {
            problems.Add($"Instance {instanceId} ({tenant}) has {table} row {extra}, which its state does not wait for.");
        }

        if (actual.Count != actual.Distinct().Count())
        {
            problems.Add($"Instance {instanceId} ({tenant}) has the same {table} row twice.");
        }
    }

    // Versions 1, 2, … with no gap; ordinals 0, 1, … in each; nothing twice. An active instance's last version is
    // the one it is at.
    private static void CheckHistory(
        List<string> problems, (string Tenant, Guid Id) key, List<(long Version, int Ordinal)> events, long? activeVersion)
    {
        if (events.Count != events.Distinct().Count())
        {
            problems.Add($"Instance {key.Id} ({key.Tenant}) has a history event written twice.");
        }

        var versions = events.GroupBy(e => e.Version).OrderBy(g => g.Key).ToList();
        for (var i = 0; i < versions.Count; i++)
        {
            if (versions[i].Key != i + 1)
            {
                problems.Add($"Instance {key.Id} ({key.Tenant}): history version {i + 1} is missing (next is {versions[i].Key}).");
                break;
            }

            var ordinals = versions[i].Select(e => e.Ordinal).Distinct().Order().ToList();
            if (!ordinals.SequenceEqual(Enumerable.Range(0, ordinals.Count)))
            {
                problems.Add($"Instance {key.Id} ({key.Tenant}): the ordinals of version {versions[i].Key} have a gap.");
            }
        }

        if (activeVersion is { } version && versions.Count > 0 && versions[^1].Key != version)
        {
            problems.Add($"Instance {key.Id} ({key.Tenant}) is at version {version}, its history ends at {versions[^1].Key}.");
        }
    }

    private static async Task<List<SideRow>> SideRowsAsync(NpgsqlDataSource db, string sql) =>
        await RowsAsync(db, sql, r => new SideRow(r.GetString(0), r.GetGuid(1), r.GetGuid(2)));

    private static async Task<List<T>> RowsAsync<T>(NpgsqlDataSource db, string sql, Func<NpgsqlDataReader, T> read)
    {
        await using var command = db.CreateCommand(sql);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<T>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    private sealed record SideRow(string Tenant, Guid Id, Guid InstanceId);
}
