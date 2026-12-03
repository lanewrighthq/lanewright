using System.Text.Json;
using Engine.Api.Problems;
using Engine.Api.Telemetry;
using Engine.Core.Execution;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Engine.Runtime;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Engine.Integration.Tests.Api;

public sealed class ProblemShapingTests : IDisposable
{
    private readonly RecordingLoggerProvider _logs = new();
    private readonly ServiceProvider _services;
    private readonly MetricRecorder _metrics;

    public ProblemShapingTests()
    {
        var services = new ServiceCollection().AddLogging(logging => logging.ClearProviders().AddProvider(_logs));
        ProblemWriter.AddEngineProblems(services);
        _services = services.BuildServiceProvider();
        _metrics = new MetricRecorder(_services.GetRequiredService<ApiMetrics>().Meter);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        _metrics.Dispose();
        _services.Dispose();
    }

    [Fact]
    public async Task Server_errors_carry_no_detail_and_a_trace_id()
    {
        var (context, body) = NewContext();

        var handled = await Handler().TryHandleAsync(context, new InvalidOperationException("Host=db;Password=secret"), Ct);

        Assert.True(handled);
        Assert.Equal(500, context.Response.StatusCode);
        var text = Text(body);
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Host=db", text, StringComparison.Ordinal);
        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        Assert.Equal("internal-error", root.GetProperty("code").GetString());
        Assert.Equal("urn:bpmn-engine:error:internal-error", root.GetProperty("type").GetString());
        Assert.Equal(500, root.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrEmpty(root.GetProperty("traceId").GetString()));
        Assert.False(root.TryGetProperty("detail", out _));
        Assert.Equal(["code", "status", "title", "traceId", "type"], Members(root));
    }

    [Fact]
    public async Task A_server_error_is_logged_once_with_its_exception()
    {
        var (context, _) = NewContext();
        var failure = new InvalidOperationException("Host=db;Password=secret");

        await Handler().TryHandleAsync(context, failure, Ct);

        var logged = Assert.Single(_logs.Named("UnexpectedFailure"));
        Assert.Equal(LogLevel.Error, logged.Level);
        Assert.Same(failure, logged.Exception);
        Assert.DoesNotContain("secret", logged.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_server_error_in_a_problem_with_extensions_keeps_only_the_code_and_the_trace_id()
    {
        var (context, body) = NewContext();
        var extensions = new Dictionary<string, object?> { ["errors"] = new[] { "Host=db;Password=secret" } };

        await new ApiProblem(ApiErrors.InternalError, "Host=db;Password=secret", extensions).ExecuteAsync(context);

        using var document = JsonDocument.Parse(Text(body));
        Assert.Equal(["code", "status", "title", "traceId", "type"], Members(document.RootElement));
    }

    [Fact]
    public async Task Retryable_problems_carry_retry_after()
    {
        var (conflicts, _) = NewContext();
        var (unavailable, _) = NewContext();

        await Handler().TryHandleAsync(conflicts, new EngineException(EngineErrorCode.TooManyConflicts, "Too many."), Ct);
        await Handler().TryHandleAsync(unavailable, new FakeDbException(isTransient: true), Ct);

        Assert.Equal(409, conflicts.Response.StatusCode);
        Assert.Equal("1", conflicts.Response.Headers.RetryAfter.ToString());
        Assert.Equal(503, unavailable.Response.StatusCode);
        Assert.Equal("5", unavailable.Response.Headers.RetryAfter.ToString());
    }

    [Fact]
    public async Task Problems_without_a_retry_rule_carry_no_retry_after()
    {
        var (context, _) = NewContext();

        await Handler().TryHandleAsync(context, new EngineException(EngineErrorCode.InstanceNotFound, "No."), Ct);

        Assert.False(context.Response.Headers.ContainsKey("Retry-After"));
    }

    [Fact]
    public async Task Engine_refusal_detail_is_the_engine_message()
    {
        var (context, body) = NewContext();
        const string message = "The tenant has no instance with the id x.";

        await Handler().TryHandleAsync(context, new EngineException(EngineErrorCode.InstanceNotFound, message), Ct);

        Assert.Equal(404, context.Response.StatusCode);
        using var document = JsonDocument.Parse(Text(body));
        Assert.Equal("instance-not-found", document.RootElement.GetProperty("code").GetString());
        Assert.Equal(message, document.RootElement.GetProperty("detail").GetString());
        Assert.Empty(_logs.Named("UnexpectedFailure"));
    }

    [Fact]
    public async Task Execution_refusal_is_a_problem_of_its_own_code()
    {
        var (context, body) = NewContext();

        await Handler().TryHandleAsync(context, new ExecutionException(ExecutionErrorCode.InstanceNotActive, "It ended."), Ct);

        Assert.Equal(409, context.Response.StatusCode);
        using var document = JsonDocument.Parse(Text(body));
        Assert.Equal("instance-not-active", document.RootElement.GetProperty("code").GetString());
        Assert.Equal("It ended.", document.RootElement.GetProperty("detail").GetString());
    }

    [Theory]
    [InlineData(400, "The request is not valid.")]
    [InlineData(408, "The request is not valid.")]
    [InlineData(413, "The request body is too large.")]
    [InlineData(415, "The content type is not supported.")]
    public async Task A_refused_request_gets_a_fixed_detail_never_the_frameworks_message(int status, string detail)
    {
        var (context, body) = NewContext();
        var refused = new BadHttpRequestException(
            "Failed to read parameter \"StartRequest request\" from the request body as JSON: {\"password\":\"hunter2\"}", status);

        await Handler().TryHandleAsync(context, refused, Ct);

        Assert.Equal(status, context.Response.StatusCode);
        var text = Text(body);
        using var document = JsonDocument.Parse(text);
        Assert.Equal(detail, document.RootElement.GetProperty("detail").GetString());
        Assert.DoesNotContain("StartRequest", text, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", text, StringComparison.Ordinal);
        Assert.Empty(_logs.Named("UnexpectedFailure"));
    }

    [Theory]
    [InlineData("code")]
    [InlineData("title")]
    [InlineData("status")]
    [InlineData("type")]
    [InlineData("detail")]
    [InlineData("instance")]
    [InlineData("traceId")]
    [InlineData("TITLE")]
    public void An_extension_cannot_take_the_place_of_a_member_of_the_problem(string name)
    {
        var extensions = new Dictionary<string, object?> { [name] = "other" };

        Assert.Throws<ArgumentException>(() => new ApiProblem(ApiErrors.InvalidInput, "x", extensions));
    }

    [Fact]
    public async Task Any_accept_header_gets_a_problem_that_is_counted_once()
    {
        var (context, body) = NewContext();
        context.Request.Headers.Accept = "text/xml";

        await new ApiProblem(ApiErrors.Unauthenticated, "No token.").ExecuteAsync(context);

        Assert.Equal(401, context.Response.StatusCode);
        Assert.Equal("application/problem+json", context.Response.ContentType);
        using var document = JsonDocument.Parse(Text(body));
        Assert.Equal("unauthenticated", document.RootElement.GetProperty("code").GetString());
        Assert.Equal(1, _metrics.Sum("engine.api.problems", ("code", "unauthenticated"), ("status", 401)));
        Assert.Single(_metrics.Measurements);
    }

    [Fact]
    public async Task Aborted_request_writes_nothing()
    {
        var (context, body) = NewContext();
        using var aborted = new CancellationTokenSource();
        context.RequestAborted = aborted.Token;
        await aborted.CancelAsync();

        var handled = await Handler().TryHandleAsync(context, new OperationCanceledException(aborted.Token), Ct);

        Assert.True(handled);
        Assert.Equal(0, body.Length);
        Assert.Equal(200, context.Response.StatusCode);
        Assert.DoesNotContain(_logs.Entries, entry => entry.Level > LogLevel.Debug);
        Assert.Empty(_metrics.Measurements);
    }

    [Fact]
    public async Task A_cancellation_of_the_engine_itself_is_a_server_error()
    {
        var (context, _) = NewContext();

        await Handler().TryHandleAsync(context, new OperationCanceledException("a timeout of ours"), Ct);

        Assert.Equal(500, context.Response.StatusCode);
        Assert.Single(_logs.Named("UnexpectedFailure"));
    }

    [Fact]
    public async Task Validation_errors_name_the_json_members_the_client_sent()
    {
        var (context, body) = NewContext();
        var validation = new HttpValidationProblemDetails(new Dictionary<string, string[]>
        {
            ["Reason"] = ["The Reason field is required."],
            ["BusinessKey"] = ["Too long."],
            ["Items[0].Name"] = ["Required."],
            ["version"] = ["Out of range."],
        })
        {
            Status = 400,
        };
        context.Response.StatusCode = 400;

        await _services.GetRequiredService<IProblemDetailsService>()
            .WriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = validation });

        using var document = JsonDocument.Parse(Text(body));
        var root = document.RootElement;
        Assert.Equal("invalid-request", root.GetProperty("code").GetString());
        Assert.Equal("urn:bpmn-engine:error:invalid-request", root.GetProperty("type").GetString());
        Assert.Equal(
            ["businessKey", "items[0].name", "reason", "version"],
            root.GetProperty("errors").EnumerateObject().Select(member => member.Name).Order(StringComparer.Ordinal));
        Assert.Equal("The Reason field is required.", root.GetProperty("errors").GetProperty("reason")[0].GetString());
    }

    [Fact]
    public async Task A_problem_of_the_api_keeps_its_extensions_in_a_client_error()
    {
        var (context, body) = NewContext();
        var extensions = new Dictionary<string, object?> { ["errors"] = new[] { "line 3: unknown element" } };

        await new ApiProblem(ApiErrors.InvalidDefinition, "The definition has errors.", extensions).ExecuteAsync(context);

        Assert.Equal(422, context.Response.StatusCode);
        using var document = JsonDocument.Parse(Text(body));
        Assert.Equal("line 3: unknown element", document.RootElement.GetProperty("errors")[0].GetString());
        Assert.Equal("The definition has errors.", document.RootElement.GetProperty("detail").GetString());
    }

    [Fact]
    public async Task Every_problem_is_counted_once_by_status_and_code()
    {
        var (first, _) = NewContext();
        var (second, _) = NewContext();
        var (third, _) = NewContext();

        await Handler().TryHandleAsync(first, new EngineException(EngineErrorCode.InstanceNotFound, "No."), Ct);
        await Handler().TryHandleAsync(second, new EngineException(EngineErrorCode.InstanceNotFound, "No."), Ct);
        await Handler().TryHandleAsync(third, new InvalidOperationException("x"), Ct);

        Assert.Equal(2, _metrics.Sum("engine.api.problems", ("code", "instance-not-found"), ("status", 404)));
        Assert.Equal(1, _metrics.Sum("engine.api.problems", ("code", "internal-error"), ("status", 500)));
        Assert.Equal(3, _metrics.Measurements.Count);
    }

    [Fact]
    public async Task A_bare_status_gets_the_code_of_its_status()
    {
        var (context, body) = NewContext();
        context.Response.StatusCode = 404;

        await _services.GetRequiredService<IProblemDetailsService>()
            .WriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = { Status = 404 } });

        using var document = JsonDocument.Parse(Text(body));
        Assert.Equal("not-found", document.RootElement.GetProperty("code").GetString());
        Assert.Equal(1, _metrics.Sum("engine.api.problems", ("code", "not-found"), ("status", 404)));
    }

    private static string[] Members(JsonElement root) =>
        [.. root.EnumerateObject().Select(member => member.Name).Order(StringComparer.Ordinal)];

    private static string Text(MemoryStream body)
    {
        body.Position = 0;
        return new StreamReader(body).ReadToEnd();
    }

    private (DefaultHttpContext Context, MemoryStream Body) NewContext()
    {
        var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = _services };
        context.Response.Body = body;
        return (context, body);
    }

    private EngineExceptionHandler Handler() => new(
        _services.GetRequiredService<IProblemDetailsService>(), _services.GetRequiredService<ILogger<EngineExceptionHandler>>());
}
