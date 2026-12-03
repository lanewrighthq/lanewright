using System.Data;
using Dapper;
using Npgsql;
using NpgsqlTypes;

namespace Engine.Persistence;

/// <summary>How the engine's values go to PostgreSQL and come back.</summary>
/// <remarks>
/// <para>
/// The persistence layer calls Dapper only through <see cref="QueryAsync{T}"/>, <see cref="QuerySingleOrDefaultAsync{T}"/>
/// and <see cref="ExecuteAsync"/>, never through Dapper's own extension methods: calling a member of this class is what
/// runs its static constructor, which sets the UTC handling up, so no class can forget to.
/// </para>
/// <para>
/// Dapper's type handlers are static, so the UTC <see cref="DateTimeOffset"/> handler set up here applies to
/// every use of Dapper in the process, also outside the engine: such a value is written as the same instant at
/// offset zero and is read back with offset zero.
/// </para>
/// </remarks>
internal static class Pg
{
    static Pg()
    {
        // Dapper maps DateTimeOffset by itself and would never ask a handler: the built-in map has to go first.
        SqlMapper.RemoveTypeMap(typeof(DateTimeOffset));
        SqlMapper.RemoveTypeMap(typeof(DateTimeOffset?));
        SqlMapper.AddTypeHandler(new UtcDateTimeOffsetHandler());
    }

    /// <summary>
    /// Sets Dapper up, once per process. Only code that uses Dapper's extension methods directly needs it (tests do);
    /// the persistence layer goes through the wrappers below.
    /// </summary>
    public static void EnsureDapper()
    {
        // The static constructor does the work.
    }

    public static Task<IEnumerable<T>> QueryAsync<T>(NpgsqlConnection connection, CommandDefinition command) =>
        connection.QueryAsync<T>(command);

    public static Task<T?> QuerySingleOrDefaultAsync<T>(NpgsqlConnection connection, CommandDefinition command) =>
        connection.QuerySingleOrDefaultAsync<T>(command);

    public static Task<int> ExecuteAsync(NpgsqlConnection connection, CommandDefinition command) =>
        connection.ExecuteAsync(command);

    /// <summary>The text in the column, or <c>null</c>.</summary>
    public static string? GetStringOrNull(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    /// <summary>The uuid in the column, or <c>null</c>.</summary>
    public static Guid? GetGuidOrNull(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetGuid(ordinal);

    /// <summary>The timestamptz in the column, or <c>null</c>.</summary>
    public static DateTimeOffset? GetDateTimeOffsetOrNull(this NpgsqlDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetFieldValue<DateTimeOffset>(ordinal);

    /// <summary>The same instant with offset zero, the only one Npgsql writes to a <c>timestamptz</c>.</summary>
    public static DateTimeOffset Utc(DateTimeOffset value) => value.ToUniversalTime();

    /// <summary>A command of a batch. Its parameters are positional: the first is <c>$1</c>.</summary>
    public static NpgsqlBatchCommand Command(string sql, params ReadOnlySpan<NpgsqlParameter> parameters)
    {
        var command = new NpgsqlBatchCommand(sql);
        foreach (var parameter in parameters)
        {
            command.Parameters.Add(parameter);
        }

        return command;
    }

    public static NpgsqlParameter Text(string? value) =>
        new() { NpgsqlDbType = NpgsqlDbType.Text, Value = (object?)value ?? DBNull.Value };

    public static NpgsqlParameter<string[]> TextArray(IReadOnlyList<string> values) =>
        new() { NpgsqlDbType = NpgsqlDbType.Array | NpgsqlDbType.Text, TypedValue = [.. values] };

    public static NpgsqlParameter<Guid> Uuid(Guid value) => new() { TypedValue = value };

    public static NpgsqlParameter Uuid(Guid? value) =>
        new() { NpgsqlDbType = NpgsqlDbType.Uuid, Value = value is { } id ? id : DBNull.Value };

    public static NpgsqlParameter<bool> Boolean(bool value) => new() { TypedValue = value };

    public static NpgsqlParameter<int> Integer(int value) => new() { TypedValue = value };

    public static NpgsqlParameter Integer(int? value) =>
        new() { NpgsqlDbType = NpgsqlDbType.Integer, Value = value is { } number ? number : DBNull.Value };

    public static NpgsqlParameter<long> Bigint(long value) => new() { TypedValue = value };

    /// <param name="utf8">The JSON text as UTF-8.</param>
    public static NpgsqlParameter<ReadOnlyMemory<byte>> Jsonb(ReadOnlyMemory<byte> utf8) =>
        new() { NpgsqlDbType = NpgsqlDbType.Jsonb, TypedValue = utf8 };

    public static NpgsqlParameter Bytea(byte[]? value) =>
        new() { NpgsqlDbType = NpgsqlDbType.Bytea, Value = (object?)value ?? DBNull.Value };

    /// <param name="json">The JSON text, or <c>null</c> for a SQL <c>NULL</c>.</param>
    public static NpgsqlParameter NullableJsonb(string? json) =>
        new() { NpgsqlDbType = NpgsqlDbType.Jsonb, Value = (object?)json ?? DBNull.Value };

    /// <summary>The instant, sent with offset zero whatever the offset of the value.</summary>
    public static NpgsqlParameter<DateTimeOffset> Timestamp(DateTimeOffset value) =>
        new() { NpgsqlDbType = NpgsqlDbType.TimestampTz, TypedValue = Utc(value) };

    // A timestamptz holds an instant. Npgsql reads it as a UTC DateTime and refuses to write another offset.
    private sealed class UtcDateTimeOffsetHandler : SqlMapper.TypeHandler<DateTimeOffset>
    {
        public override void SetValue(IDbDataParameter parameter, DateTimeOffset value) => parameter.Value = Utc(value);

        public override DateTimeOffset Parse(object value) => value switch
        {
            DateTimeOffset offset => Utc(offset),
            DateTime { Kind: DateTimeKind.Utc } time => new DateTimeOffset(time),
            _ => throw new DataException($"A timestamptz value was expected, not {value.GetType().Name}."),
        };
    }
}
