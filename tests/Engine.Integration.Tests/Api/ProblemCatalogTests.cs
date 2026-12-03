using System.Reflection;
using System.Text.Json;
using Engine.Api.Problems;
using Engine.Core.Execution;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Runtime;

namespace Engine.Integration.Tests.Api;

public class ProblemCatalogTests
{
    // Every row of the mapping table (K64, K65). The source is an engine or execution error code by name, or
    // "code:" (an API code with no exception of its own), "exception:" or "status:".
    [Theory]
    [InlineData("DefinitionNotFound", 404, "definition-not-found", null)]
    [InlineData("InstanceNotFound", 404, "instance-not-found", null)]
    [InlineData("TaskNotFound", 404, "task-not-found", null)]
    [InlineData("IncidentNotFound", 404, "incident-not-found", null)]
    [InlineData("InvalidInput", 400, "invalid-input", null)]
    [InlineData("InvalidVariables", 400, "invalid-variables", null)]
    [InlineData("IdempotencyKeyReused", 422, "idempotency-key-reused", null)]
    [InlineData("StateTooLarge", 422, "state-too-large", null)]
    [InlineData("UnknownStartEvent", 422, "unknown-start-event", null)]
    [InlineData("code:invalid-definition", 422, "invalid-definition", null)]
    [InlineData("InstanceNotActive", 409, "instance-not-active", null)]
    [InlineData("InstanceAlreadyStarted", 409, "instance-already-started", null)]
    [InlineData("TooManyConflicts", 409, "too-many-conflicts", 1)]
    [InlineData("code:task-claimed", 409, "task-claimed", null)]
    [InlineData("exception:caller-rejected", 403, "invalid-identity", null)]
    [InlineData("exception:bad-request-400", 400, "invalid-request", null)]
    [InlineData("exception:bad-request-413", 413, "request-too-large", null)]
    [InlineData("exception:bad-request-415", 415, "unsupported-media-type", null)]
    [InlineData("exception:transient-database", 503, "database-unavailable", 5)]
    [InlineData("exception:other", 500, "internal-error", null)]
    [InlineData("exception:json", 500, "internal-error", null)]
    [InlineData("status:401", 401, "unauthenticated", null)]
    [InlineData("status:403", 403, "forbidden", null)]
    [InlineData("status:404", 404, "not-found", null)]
    [InlineData("status:405", 405, "method-not-allowed", null)]
    public void Problem_codes_are_stable(string source, int status, string code, int? retryAfter)
    {
        var problem = Resolve(source);

        Assert.Equal(status, problem.Status);
        Assert.Equal(code, problem.Code);
        Assert.Equal(retryAfter, problem.RetryAfterSeconds);
    }

    [Fact]
    public void Every_engine_error_code_has_a_problem()
    {
        foreach (var code in Enum.GetValues<EngineErrorCode>())
        {
            var problem = ProblemCatalog.For(code);

            Assert.Contains(problem.Code, ApiErrors.All);
            Assert.InRange(problem.Status, 400, 599);
        }
    }

    [Fact]
    public void Every_execution_error_code_has_a_problem()
    {
        foreach (var code in Enum.GetValues<ExecutionErrorCode>())
        {
            var problem = ProblemCatalog.For(code);

            Assert.Contains(problem.Code, ApiErrors.All);
            Assert.InRange(problem.Status, 400, 599);
        }
    }

    [Fact]
    public void Unknown_error_codes_are_refused()
    {
        Assert.Throws<ArgumentException>(() => ProblemCatalog.For("no-such-code"));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProblemCatalog.For((EngineErrorCode)999));
        Assert.Throws<ArgumentOutOfRangeException>(() => ProblemCatalog.For((ExecutionErrorCode)999));
    }

    [Fact]
    public void Every_code_has_a_catalog_entry()
    {
        foreach (var code in ApiErrors.All)
        {
            var problem = ProblemCatalog.For(code);

            Assert.Equal(code, problem.Code);
            Assert.InRange(problem.Status, 400, 599);
            Assert.False(string.IsNullOrWhiteSpace(problem.Title));
        }
    }

    [Fact]
    public void The_list_of_codes_holds_every_constant_once()
    {
        var constants = typeof(ApiErrors).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToList();

        Assert.Equal(constants.Order(StringComparer.Ordinal), ApiErrors.All.Order(StringComparer.Ordinal));
        Assert.Equal(constants.Count, constants.Distinct().Count());
    }

    [Fact]
    public void Transient_database_failure_is_503_and_others_are_500()
    {
        var transient = ProblemCatalog.ForException(new FakeDbException(isTransient: true));
        var permanent = ProblemCatalog.ForException(new FakeDbException(isTransient: false));

        Assert.Equal((503, ApiErrors.DatabaseUnavailable, 5), (transient.Status, transient.Code, transient.RetryAfterSeconds));
        Assert.Equal((500, ApiErrors.InternalError, (int?)null), (permanent.Status, permanent.Code, permanent.RetryAfterSeconds));
    }

    // No code on the request path wraps a DbException (the runtime and persistence let Npgsql's exceptions through, and
    // EngineException is never built with an inner one), so only the top-level exception decides: a wrapped failure is
    // an internal error, not a 503. If a layer ever wraps one, ForException has to look inside, and this test changes.
    [Fact]
    public void A_database_failure_inside_another_exception_is_an_internal_error()
    {
        var wrapped = new InvalidOperationException("wrapper", new FakeDbException(isTransient: true));

        Assert.Equal(ApiErrors.InternalError, ProblemCatalog.ForException(wrapped).Code);
    }

    [Theory]
    [InlineData(400, "The request is not valid.")]
    [InlineData(408, "The request is not valid.")]
    [InlineData(413, "The request body is too large.")]
    [InlineData(415, "The content type is not supported.")]
    public void A_refused_request_has_a_fixed_detail_and_an_engine_refusal_keeps_its_message(int status, string detail)
    {
        var refused = new Microsoft.AspNetCore.Http.BadHttpRequestException("Failed to read parameter \"Foo foo\"", status);
        var refusal = new EngineException(EngineErrorCode.InstanceNotFound, "No instance x.");

        Assert.Equal(detail, ProblemCatalog.DetailFor(refused, ProblemCatalog.ForException(refused)));
        Assert.Equal("No instance x.", ProblemCatalog.DetailFor(refusal, ProblemCatalog.ForException(refusal)));
    }

    [Theory]
    [InlineData(400, "invalid-request")]
    [InlineData(401, "unauthenticated")]
    [InlineData(403, "forbidden")]
    [InlineData(404, "not-found")]
    [InlineData(405, "method-not-allowed")]
    [InlineData(413, "request-too-large")]
    [InlineData(415, "unsupported-media-type")]
    [InlineData(406, "invalid-request")]
    [InlineData(500, "internal-error")]
    [InlineData(502, "internal-error")]
    [InlineData(503, "internal-error")]
    public void A_bare_status_has_a_code(int status, string code) => Assert.Equal(code, ProblemCatalog.CodeForStatus(status));

    [Fact]
    public void A_bad_request_keeps_its_own_status()
    {
        var problem = ProblemCatalog.ForException(new Microsoft.AspNetCore.Http.BadHttpRequestException("x", 408));

        Assert.Equal(408, problem.Status);
        Assert.Equal(ApiErrors.InvalidRequest, problem.Code);
    }

    private static ApiError Resolve(string source)
    {
        var (kind, name) = source.Split(':', 2) is [var k, var n] ? (k, n) : ("", source);
        return kind switch
        {
            "" when Enum.TryParse<EngineErrorCode>(name, out var engine) => ProblemCatalog.For(engine),
            "" => ProblemCatalog.For(Enum.Parse<ExecutionErrorCode>(name)),
            "code" => ProblemCatalog.For(name),
            "status" => ProblemCatalog.For(ProblemCatalog.CodeForStatus(int.Parse(name, System.Globalization.CultureInfo.InvariantCulture))),
            _ => ProblemCatalog.ForException(Exception(name)),
        };
    }

    private static Exception Exception(string name) => name switch
    {
        "caller-rejected" => new Engine.Api.Auth.CallerRejectedException("The claim 'sub' is missing."),
        "bad-request-400" => new Microsoft.AspNetCore.Http.BadHttpRequestException("x", 400),
        "bad-request-413" => new Microsoft.AspNetCore.Http.BadHttpRequestException("x", 413),
        "bad-request-415" => new Microsoft.AspNetCore.Http.BadHttpRequestException("x", 415),
        "transient-database" => new FakeDbException(isTransient: true),
        "json" => new JsonException("a newer state schema"),
        _ => new InvalidOperationException("Host=db;Password=secret"),
    };
}
