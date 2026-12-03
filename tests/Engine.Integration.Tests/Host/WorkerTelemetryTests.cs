using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Engine.Integration.Tests.Host;

/// <summary>
/// A worker node polls the database all day. Its commands have no parent activity, and a span for each would be a root
/// span of its own: about a thousand every two minutes of idleness. A database command is traced only inside a request or
/// an engine command.
/// </summary>
public class WorkerTelemetryTests(PostgresFixture fixture) : ApiTest(fixture)
{
    private readonly TelemetryCapture _capture = new();

    protected override string Roles => "worker";

    protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        // Polls at once and often, so that the loops have run many times by the time the host answers.
        ["Engine:Jobs:PollInterval"] = "00:00:00.050",
        ["Engine:Outbox:PollInterval"] = "00:00:00.050",
    };

    protected override void ConfigureServices(IServiceCollection services) => _capture.AddTo(services);

    private const string ProbeSql =
        "SELECT coalesce(sum(coalesce(idx_scan, 0) + seq_scan), 0)::bigint FROM pg_stat_user_tables WHERE relname = 'job'";

    // The reads of the job table by the job loops, which the server counts: the proof that they have polled.
    private Task<long> JobTableReadsAsync() => ScalarAsync<long>(ProbeSql);

    [Fact]
    public async Task An_idle_worker_makes_no_database_command_span()
    {
        // The migrations at start and the loops' polls are database commands with no parent.
        using var client = Api.ClientAs(null);
        await client.GetAsync("/health/live", Ct);
        var before = await JobTableReadsAsync();
        await Eventually.AssertAsync(async () => await JobTableReadsAsync() > before);

        // The test's own query is a span (the process listens to Npgsql), and a physical connection that opens is a CONNECT span;
        // a command of the worker is neither.
        // Every activity listener of the process hears every host of it, so only the spans of this test's database count.
        var database = new NpgsqlConnectionStringBuilder(Database.ConnectionString).Database;
        var commands = _capture.Spans
            .Where(span => span.Source == "Npgsql" && span.Tags.TryGetValue("db.namespace", out var name) && name == database)
            .Where(span => span.Tags.ContainsKey("db.query.text"))
            .ToList();
        Assert.NotEmpty(commands);
        Assert.All(commands, span => Assert.Equal(ProbeSql, span.Tags["db.query.text"]));
    }
}
