using System.Text.Json.Nodes;
using Dapper;
using Engine.Core.Execution;
using Engine.Core.Tests.Harness;
using Engine.Persistence;
using Engine.Persistence.Definitions;
using Engine.Persistence.History;
using Engine.Persistence.Instances;
using Engine.Persistence.Outbox;
using Engine.Runtime;
using Engine.Runtime.Commands;
using Engine.Runtime.History;
using Engine.Runtime.Hosting;
using Engine.Runtime.Jobs;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Npgsql;

namespace Engine.Integration.Tests.Infrastructure;

public sealed record TaskRow(
    Guid Id,
    Guid InstanceId,
    string ElementId,
    string? Assignee,
    string[] CandidateGroups,
    string? FormKey,
    DateTimeOffset CreatedAt);

public sealed record JobRow(
    Guid Id,
    string Kind,
    Guid? InstanceId,
    Guid? DefinitionId,
    string ElementId,
    string? HandlerType,
    DateTimeOffset DueAt,
    int Retries,
    int Attempts,
    string? LockedBy,
    DateTimeOffset? LockedUntil);

public sealed record IncidentRow(Guid Id, Guid InstanceId, string ElementId, Guid? JobId, string Code, string Message);

/// <summary>
/// The runtime as a host would set it up, on a database of its own (or a shared one), with a fake clock unless
/// real time is asked for. Hosted services are not started. One <see cref="RecordingHandler"/> serves the
/// <c>send-email</c> service tasks of every worker.
/// </summary>
public sealed class RuntimeHarness : IAsyncDisposable
{
    public const string Tenant = "t1";

    /// <summary>The handler type the <see cref="Handler"/> is registered for.</summary>
    public const string HandlerType = "send-email";

    public static readonly DateTimeOffset StartTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly ServiceProvider _services;
    private readonly FakeTimeProvider? _time;
    private readonly bool _ownsDatabase;

    static RuntimeHarness() => Pg.EnsureDapper();

    private RuntimeHarness(
        TestDatabase database,
        bool ownsDatabase,
        ServiceProvider services,
        FakeTimeProvider? time,
        RecordingHandler handler,
        RecordingLoggerProvider logs)
    {
        Logs = logs;
        Database = database;
        _ownsDatabase = ownsDatabase;
        _services = services;
        _time = time;
        Handler = handler;
        Engine = services.GetRequiredService<IProcessEngine>();
        Commands = services.GetRequiredService<CommandProcessor>();
        Store = services.GetRequiredService<InterceptingInstanceStore>();
        Jobs = services.GetRequiredService<JobExecutor>();
    }

    public TestDatabase Database { get; }

    public NpgsqlDataSource Db => Database.DataSource;

    public IServiceProvider Services => _services;

    /// <exception cref="InvalidOperationException">The harness runs in real time.</exception>
    public FakeTimeProvider Time =>
        _time ?? throw new InvalidOperationException("This harness runs in real time and has no fake clock.");

    public IProcessEngine Engine { get; }

    internal CommandProcessor Commands { get; }

    public InterceptingInstanceStore Store { get; }

    /// <summary>The worker of the harness.</summary>
    internal JobExecutor Jobs { get; }

    /// <summary>The handler of the <see cref="HandlerType"/> service tasks, shared by every worker.</summary>
    public RecordingHandler Handler { get; }

    /// <summary>Everything the runtime logged.</summary>
    public RecordingLoggerProvider Logs { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <param name="configure">Runs after the harness's own registrations, so it can replace them.</param>
    /// <param name="database">A database to share with another harness; by default a new one of its own.</param>
    public static async Task<RuntimeHarness> CreateAsync(
        PostgresFixture fixture,
        Action<IServiceCollection>? configure = null,
        bool realTime = false,
        TestDatabase? database = null)
    {
        ArgumentNullException.ThrowIfNull(fixture);

        var db = database ?? await fixture.CreateDatabaseAsync();
        var time = realTime ? null : new FakeTimeProvider(StartTime);
        var services = new ServiceCollection();
        var logs = new RecordingLoggerProvider();
        services.AddLogging(logging => logging.AddProvider(logs));
        services.AddSingleton(db.DataSource);
        if (time is not null)
        {
            services.AddSingleton<TimeProvider>(time);
            // A delay on a fake clock never ends by itself.
            services.Configure<CommandProcessorOptions>(options => options.ConflictBackoffBase = TimeSpan.Zero);
        }

        services.AddSingleton(provider =>
            new InterceptingInstanceStore(new PostgresInstanceStore(provider.GetRequiredService<NpgsqlDataSource>())));
        services.AddSingleton<IInstanceStore>(provider => provider.GetRequiredService<InterceptingInstanceStore>());
        // One instance for every scope, so that the test sees each call (F3).
        var handler = new RecordingHandler();
        services.AddKeyedSingleton<IServiceTaskHandler>(HandlerType, handler);
        services.AddEngineRuntime();
        configure?.Invoke(services);

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        return new RuntimeHarness(db, ownsDatabase: database is null, provider, time, handler, logs);
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        if (_ownsDatabase)
        {
            await Database.DisposeAsync();
        }
    }

    /// <summary>Runs rounds of the worker until one finds no job due.</summary>
    /// <returns>How many jobs the rounds took.</returns>
    public async Task<int> RunJobsAsync()
    {
        var total = 0;
        for (int taken; (taken = await Jobs.RunOnceAsync(Ct)) > 0;)
        {
            total += taken;
        }

        return total;
    }

    /// <summary>Moves the fake clock on, then runs the jobs that are due.</summary>
    public Task AdvanceAsync(TimeSpan by)
    {
        Time.Advance(by);
        return RunJobsAsync();
    }

    /// <summary>A second worker on the same services, with the options of the first but its own id.</summary>
    internal JobExecutor NewExecutor(string workerId)
    {
        var current = Services.GetRequiredService<IOptions<JobExecutorOptions>>().Value;
        return ActivatorUtilities.CreateInstance<JobExecutor>(Services, Options.Create(new JobExecutorOptions
        {
            WorkerId = workerId,
            BatchSize = current.BatchSize,
            MaxConcurrency = current.MaxConcurrency,
            TimerConcurrency = current.TimerConcurrency,
            PollInterval = current.PollInterval,
            LeaseDuration = current.LeaseDuration,
            HandlerTimeout = current.HandlerTimeout,
            ShutdownGrace = current.ShutdownGrace,
            RetryBackoffBase = current.RetryBackoffBase,
            RetryBackoffMax = current.RetryBackoffMax,
        }));
    }

    /// <summary>Runs rounds of the outbox dispatcher until one finds nothing.</summary>
    /// <returns>The totals of the rounds.</returns>
    public async Task<DispatchResult> DispatchAsync()
    {
        var dispatcher = Services.GetRequiredService<OutboxDispatcher>();
        var total = new DispatchResult(0, 0, 0);
        for (DispatchResult round; (round = await dispatcher.DispatchOnceAsync(Ct)).Rows > 0;)
        {
            total = new DispatchResult(total.Rows + round.Rows, total.Events + round.Events, total.SetAside + round.SetAside);
        }

        return total;
    }

    /// <summary>The instance's history, after dispatching whatever is waiting.</summary>
    public async Task<IReadOnlyList<HistoryEntry>> HistoryAsync(Guid instanceId)
    {
        await DispatchAsync();
        return await Services.GetRequiredService<HistoryStore>().ReadAsync(Tenant, instanceId, Ct);
    }

    /// <exception cref="InvalidOperationException">The process does not deploy; the message lists the errors.</exception>
    public Task<DeployedDefinition> DeployAsync(string processBody, string processId = "p") =>
        DeployXmlAsync(BpmnXml.Wrap(processBody, processId));

    public Task<DeployedDefinition> DeployFixtureAsync(string file) => DeployXmlAsync(Fixtures.Read(file));

    public async Task<Guid> StartAsync(string key = "p", JsonObject? vars = null, string? businessKey = null) =>
        (await Engine.StartAsync(Tenant, key, vars, businessKey, ct: Ct)).InstanceId;

    /// <summary>Starts instances one after another; each gets a copy of the variables.</summary>
    public async Task<List<Guid>> StartManyAsync(int count, string key = "p", JsonObject? vars = null)
    {
        var ids = new List<Guid>();
        for (var i = 0; i < count; i++)
        {
            ids.Add(await StartAsync(key, vars?.DeepClone().AsObject()));
        }

        return ids;
    }

    /// <summary>Completes the one open task of the instance at the element.</summary>
    public async Task<CommandResult> CompleteTaskAsync(Guid instanceId, string elementId, JsonObject? vars = null, string by = "user")
    {
        var task = Assert.Single(await TasksAsync(instanceId), row => row.ElementId == elementId);
        return await Engine.CompleteUserTaskAsync(Tenant, task.Id, vars, by, ct: Ct);
    }

    /// <summary>The open tasks of the tenant, or of one instance, by element.</summary>
    public async Task<IReadOnlyList<TaskRow>> TasksAsync(Guid? instanceId = null)
    {
        // Read without Dapper, which cannot hand a text[] to a record's constructor.
        await using var command = Db.CreateCommand(
            """
            SELECT id, instance_id, element_id, assignee, candidate_groups, form_key, created_at FROM user_task
            WHERE tenant_id = $1 AND ($2::uuid IS NULL OR instance_id = $2)
            ORDER BY element_id, id
            """);
        command.Parameters.Add(new NpgsqlParameter { Value = Tenant });
        command.Parameters.Add(new NpgsqlParameter { NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Uuid, Value = (object?)instanceId ?? DBNull.Value });
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<TaskRow>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new TaskRow(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                await reader.IsDBNullAsync(3, Ct) ? null : reader.GetString(3),
                reader.GetFieldValue<string[]>(4),
                await reader.IsDBNullAsync(5, Ct) ? null : reader.GetString(5),
                reader.GetFieldValue<DateTimeOffset>(6)));
        }

        return rows;
    }

    /// <summary>The jobs of the tenant, or of one instance, by due time.</summary>
    public Task<IReadOnlyList<JobRow>> JobsAsync(Guid? instanceId = null) => QueryAsync<JobRow>(
        """
        SELECT id AS Id, kind AS Kind, instance_id AS InstanceId, definition_id AS DefinitionId, element_id AS ElementId,
               handler_type AS HandlerType, due_at AS DueAt, retries AS Retries, attempts AS Attempts,
               locked_by AS LockedBy, locked_until AS LockedUntil
        FROM job WHERE tenant_id = @Tenant AND (@instanceId::uuid IS NULL OR instance_id = @instanceId)
        ORDER BY due_at, id
        """,
        new { Tenant, instanceId });

    public Task<IReadOnlyList<IncidentRow>> IncidentsAsync(Guid? instanceId = null) => QueryAsync<IncidentRow>(
        """
        SELECT id AS Id, instance_id AS InstanceId, element_id AS ElementId, job_id AS JobId, code AS Code, message AS Message
        FROM incident WHERE tenant_id = @Tenant AND (@instanceId::uuid IS NULL OR instance_id = @instanceId)
        ORDER BY created_at, id
        """,
        new { Tenant, instanceId });

    /// <summary>The version of the active instance; <c>null</c> once it has ended (or never was).</summary>
    public Task<long?> VersionAsync(Guid instanceId) => ScalarAsync<long?>(
        "SELECT version FROM process_instance WHERE tenant_id = @Tenant AND id = @instanceId", new { Tenant, instanceId });

    public async Task<InstanceState?> StateAsync(Guid instanceId) =>
        await Store.LoadAsync(Tenant, InstanceTarget.Instance(instanceId), Ct) is { } stored
            ? InstanceStateSerializer.Deserialize(stored.StateJson)
            : null;

    public Task<InstanceView?> FindAsync(Guid instanceId) => Store.FindAsync(Tenant, instanceId, Ct);

    public async Task<T> ScalarAsync<T>(string sql, object? args = null)
    {
        await using var connection = await Db.OpenConnectionAsync(Ct);
        return (await connection.ExecuteScalarAsync<T>(new CommandDefinition(sql, args, cancellationToken: Ct)))!;
    }

    private async Task<IReadOnlyList<T>> QueryAsync<T>(string sql, object args)
    {
        await using var connection = await Db.OpenConnectionAsync(Ct);
        return (await connection.QueryAsync<T>(new CommandDefinition(sql, args, cancellationToken: Ct))).AsList();
    }

    private async Task<DeployedDefinition> DeployXmlAsync(string xml)
    {
        var result = await Engine.DeployAsync(Tenant, xml, Ct);
        return result.Definition ?? throw new InvalidOperationException(
            "The process does not deploy: " + string.Join("; ", result.Errors.Select(e => $"{e.Code} ({e.ElementId}): {e.Message}")));
    }
}
