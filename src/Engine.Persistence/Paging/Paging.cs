using Npgsql;

namespace Engine.Persistence.Paging;

/// <summary>How a list is read one page at a time.</summary>
internal static class Paging
{
    /// <summary>"Before everything": a page that starts here is the first, so that one SQL text serves every page.</summary>
    public static TimeKey Start => new(DateTimeOffset.MinValue, Guid.Empty);

    /// <summary>
    /// Runs the command, whose SQL ends with <c>LIMIT $n</c> where <c>$n</c> is the parameter after the ones it holds;
    /// that parameter is added here, as <paramref name="limit"/> + 1. The extra row only says that the list goes on, and
    /// is not part of the page.
    /// </summary>
    /// <param name="limit">At least 1.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is below 1 or has no room for the extra row.</exception>
    public static async Task<Page<T>> ReadAsync<T>(
        NpgsqlCommand command, int limit, Func<NpgsqlDataReader, T> read, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(read);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(limit, int.MaxValue);

        command.Parameters.Add(Pg.Integer(limit + 1));
        var items = new List<T>();
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            items.Add(read(reader));
        }

        var hasMore = items.Count > limit;
        if (hasMore)
        {
            items.RemoveAt(limit);
        }

        return new Page<T>(items, hasMore);
    }
}
