using Engine.LoadTests.Processes;
using Engine.LoadTests.Seeding;
using Npgsql;

namespace Engine.LoadTests.Database;

/// <summary>Reads what a database holds of the seeded dataset.</summary>
internal sealed class DatasetReader(NpgsqlDataSource dataSource)
{
    /// <param name="exact"><c>count(*)</c> when true; the planner's estimates (J20) when false, which cannot tell the two tasks apart.</param>
    /// <exception cref="InvalidOperationException">An estimate was asked for and a table has never been analyzed.</exception>
    public async Task<DatasetCounts> CountsAsync(bool exact, CancellationToken ct)
    {
        if (exact)
        {
            return new DatasetCounts(
                await ScalarAsync(StatSql.InstanceCount, [], ct),
                await ScalarAsync(StatSql.TaskCountByElement, [LoadProcesses.Review], ct),
                await ScalarAsync(StatSql.TaskCountByElement, [LoadProcesses.Approve], ct));
        }

        return new DatasetCounts(
            await EstimateAsync(StatSql.ProcessInstanceTable, ct), await EstimateAsync(StatSql.UserTaskTable, ct), AtApprove: 0, Estimated: true);
    }

    /// <summary>The active instances, counted: a run compares the count before and after it.</summary>
    /// <summary>
    /// The active instances: counted when <paramref name="exact"/>, else the planner's estimate. A count of the 2 M dataset after a
    /// 30-minute run took longer than the command timeout (its pages were no longer all-visible), and the run lost its result.
    /// </summary>
    public Task<long> ActiveInstancesAsync(bool exact, CancellationToken ct) =>
        exact ? ScalarAsync(StatSql.InstanceCount, [], ct) : EstimateAsync(StatSql.ProcessInstanceTable, ct);

    public Task<long> OutboxPendingAsync(CancellationToken ct) => ScalarAsync(StatSql.OutboxCount, [], ct);

    private async Task<long> EstimateAsync(string table, CancellationToken ct) =>
        await ScalarAsync(StatSql.EstimatedRows, [table], ct) is var rows and >= 0
            ? rows
            : throw new InvalidOperationException($"The table {table} has no statistics yet: run VACUUM (ANALYZE) first.");

    private Task<long> ScalarAsync(string sql, object[] parameters, CancellationToken ct) => StatQuery.CountAsync(dataSource, sql, parameters, ct);
}
