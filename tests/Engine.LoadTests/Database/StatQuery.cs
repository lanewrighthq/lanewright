using Npgsql;

namespace Engine.LoadTests.Database;

/// <summary>The one way the tool runs a read: constant text from <see cref="StatSql"/>, its values as parameters, rows mapped by the caller.</summary>
internal static class StatQuery
{
    public static async Task<IReadOnlyList<T>> RowsAsync<T>(
        NpgsqlDataSource dataSource, string sql, NpgsqlParameter[] parameters, Func<NpgsqlDataReader, T> read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(dataSource);

        await using var command = dataSource.CreateCommand(sql);
        command.Parameters.AddRange(parameters);
        await using var reader = await command.ExecuteReaderAsync(ct);
        var rows = new List<T>();
        while (await reader.ReadAsync(ct))
        {
            rows.Add(read(reader));
        }

        return rows;
    }

    /// <summary>A query of one row and one number.</summary>
    public static async Task<long> CountAsync(NpgsqlDataSource dataSource, string sql, object[] values, CancellationToken ct) =>
        (await RowsAsync(
            dataSource,
            sql,
            [.. values.Select(value => new NpgsqlParameter { Value = value })],
            row => row.GetInt64(0),
            ct)).Single();
}
