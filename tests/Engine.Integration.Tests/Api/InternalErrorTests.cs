using System.Globalization;
using System.Text.Json.Nodes;
using Engine.Api.Problems;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Definitions;
using Engine.Runtime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Engine.Integration.Tests.Api;

/// <summary>The shape of the answers to a failure the engine does not explain, through a real endpoint.</summary>
public class InternalErrorTests(PostgresFixture fixture) : ApiTest(fixture)
{
    private const string Start = "/process-definitions/p/start";

    private Exception _failure = new InvalidOperationException("Host=db;Password=secret");

    protected override void ConfigureServices(IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.RemoveAll<IProcessEngine>();
        services.AddSingleton<IProcessEngine>(_ => new FailingEngine(() => _failure));
    }

    [Fact]
    public async Task Unexpected_failure_is_a_bare_500()
    {
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.SendJsonAsync(HttpMethod.Post, Start, "{}");

        var problem = await response.AssertProblemAsync(500, ApiErrors.InternalError);
        Assert.Null(problem.Detail);
        AssertCatalogTitle(problem, ApiErrors.InternalError);
        Assert.Equal(
            ["code", "status", "title", "traceId", "type"],
            problem.Raw.EnumerateObject().Select(member => member.Name).Order(StringComparer.Ordinal));
        var text = problem.Raw.GetRawText();
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Host=db", text, StringComparison.Ordinal);
        Assert.False(response.Headers.Contains("Retry-After"));
        var logged = Assert.Single(Api.Logs.Named("UnexpectedFailure"));
        Assert.Same(_failure, logged.Exception);
        Assert.Contains(LoggedResponse(ApiErrors.InternalError), logged.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Transient_database_failure_is_503_with_retry_after()
    {
        _failure = new FakeDbException(isTransient: true);
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.SendJsonAsync(HttpMethod.Post, Start, "{}");

        var problem = await response.AssertProblemAsync(503, ApiErrors.DatabaseUnavailable);
        AssertCatalogTitle(problem, ApiErrors.DatabaseUnavailable);
        Assert.Equal(
            ProblemCatalog.For(ApiErrors.DatabaseUnavailable).RetryAfterSeconds?.ToString(CultureInfo.InvariantCulture),
            response.Headers.RetryAfter?.ToString());
        Assert.DoesNotContain("secret", problem.Raw.GetRawText(), StringComparison.Ordinal);
        // A server error is logged once, and the entry says what the response really was.
        var logged = Assert.Single(Api.Logs.Named("UnexpectedFailure"));
        Assert.Same(_failure, logged.Exception);
        Assert.Contains(LoggedResponse(ApiErrors.DatabaseUnavailable), logged.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(ApiErrors.InternalError, logged.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Permanent_database_failure_is_a_bare_500()
    {
        _failure = new FakeDbException(isTransient: false);
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.SendJsonAsync(HttpMethod.Post, Start, "{}");

        var problem = await response.AssertProblemAsync(500, ApiErrors.InternalError);
        Assert.Null(problem.Detail);
        AssertCatalogTitle(problem, ApiErrors.InternalError);
        Assert.DoesNotContain("secret", problem.Raw.GetRawText(), StringComparison.Ordinal);
        Assert.Same(_failure, Assert.Single(Api.Logs.Named("UnexpectedFailure")).Exception);
    }

    // The title is the catalog's, the one source of the fixed text of a problem.
    private static void AssertCatalogTitle(ProblemBody problem, string code) =>
        Assert.Equal(ProblemCatalog.For(code).Title, problem.Raw.GetProperty("title").GetString());

    // The recorder keeps the text of an entry, not its state: "{Status} {Code}" as the log message writes them.
    private static string LoggedResponse(string code) => $"{ProblemCatalog.For(code).Status} {code}";

    // An engine whose start fails the way the test says; the rest of the surface is not used here.
    private sealed class FailingEngine(Func<Exception> failure) : IProcessEngine
    {
        public Task<CommandResult> StartAsync(
            string tenantId,
            string definitionKey,
            JsonObject? variables = null,
            string? businessKey = null,
            string? idempotencyKey = null,
            CancellationToken ct = default) => Task.FromException<CommandResult>(failure());

        public Task<DeploymentResult> DeployAsync(string tenantId, string xml, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CommandResult> CompleteUserTaskAsync(
            string tenantId, Guid taskId, JsonObject? variables, string completedBy, string? idempotencyKey = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CommandResult> SetVariablesAsync(
            string tenantId, Guid instanceId, JsonObject variables, string? idempotencyKey = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CommandResult> CancelAsync(
            string tenantId, Guid instanceId, string reason, string? idempotencyKey = null, CancellationToken ct = default) =>
            throw new NotSupportedException();

        public Task<CommandResult> RetryIncidentAsync(
            string tenantId, Guid incidentId, string? idempotencyKey = null, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
