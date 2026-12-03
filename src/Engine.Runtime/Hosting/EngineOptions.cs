namespace Engine.Runtime.Hosting;

public sealed class EngineOptions
{
    /// <summary>What the engine prepares statements for when neither this nor the connection string says otherwise.</summary>
    internal const int DefaultMaxAutoPrepare = 64;

    /// <summary>The PostgreSQL database of the engine; used unless an <c>NpgsqlDataSource</c> is registered.</summary>
    public string ConnectionString { get; set; } = "";

    /// <summary>Whether the host brings the schema up to date before anything else runs.</summary>
    public bool MigrateOnStartup { get; set; } = true;

    /// <summary>Npgsql's Maximum Pool Size for the engine's data source; null keeps the connection string's value.</summary>
    public int? MaxPoolSize { get; set; }

    /// <summary>
    /// Npgsql's Max Auto Prepare. Every engine SQL text is constant, so preparing them saves a parse per statement.
    /// Null keeps the connection string's value if it has one, and is 64 if it has none.
    /// </summary>
    public int? MaxAutoPrepare { get; set; }

    /// <summary>These options, if every one is in range.</summary>
    /// <exception cref="ArgumentException">An option is out of range; the message names it.</exception>
    internal EngineOptions Validated()
    {
        const string owner = "engine";
        OptionChecks.Require(MaxPoolSize is null or >= 1, owner, $"MaxPoolSize ({MaxPoolSize}) must be null or at least 1.");
        OptionChecks.Require(MaxAutoPrepare is null or >= 0, owner, $"MaxAutoPrepare ({MaxAutoPrepare}) must be null or at least 0.");
        return this;
    }
}
