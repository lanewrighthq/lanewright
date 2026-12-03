using Engine.Api.Problems;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Engine.Integration.Tests.Api;

public class EdgeSetupTests(PostgresFixture fixture) : ApiTest(fixture)
{
    private const string Crash = "crash";

    protected override IReadOnlyDictionary<string, string?> Settings => new Dictionary<string, string?>
    {
        ["Api:MaxRequestBodyBytes"] = "2048",
    };

    protected override void ConfigureServices(IServiceCollection services) =>
        services.AddSingleton<IAuthorizationHandler, FailingForCrash>();

    // No endpoint reads a body yet, so the framework's refusals are thrown from the pipeline as it throws them: the
    // message names a parameter, a type and the input, none of which may reach the client.
    [Theory]
    [InlineData("bad400", 400, "invalid-request", "The request is not valid.")]
    [InlineData("big413", 413, "request-too-large", "The request body is too large.")]
    [InlineData("media415", 415, "unsupported-media-type", "The content type is not supported.")]
    public async Task A_refused_request_answers_with_a_fixed_detail(string user, int status, string code, string detail)
    {
        using var client = Api.ClientAs(TestCaller.Alice with { Subject = user });

        var response = await client.GetAsync("/me", Ct);

        var problem = await response.AssertProblemAsync(status, code);
        Assert.Equal(detail, problem.Detail);
        var text = problem.Raw.GetRawText();
        Assert.DoesNotContain("StartRequest", text, StringComparison.Ordinal);
        Assert.DoesNotContain("hunter2", text, StringComparison.Ordinal);
        Assert.Empty(Api.Logs.Named("UnexpectedFailure"));
    }

    [Fact]
    public async Task An_unexpected_failure_in_the_pipeline_is_a_bare_500_logged_once()
    {
        using var client = Api.ClientAs(TestCaller.Alice with { Subject = Crash });

        var response = await client.GetAsync("/me", Ct);

        var problem = await response.AssertProblemAsync(500, ApiErrors.InternalError);
        Assert.Null(problem.Detail);
        Assert.Equal(
            ["code", "status", "title", "traceId", "type"],
            problem.Raw.EnumerateObject().Select(member => member.Name).Order(StringComparer.Ordinal));
        var text = problem.Raw.GetRawText();
        Assert.DoesNotContain("secret", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Host=db", text, StringComparison.Ordinal);
        var logged = Assert.Single(Api.Logs.Named("UnexpectedFailure"));
        Assert.IsType<InvalidOperationException>(logged.Exception);
        // The exception-handler middleware logs nothing more for an exception that a handler took (ASP.NET Core 10).
        Assert.DoesNotContain(
            Api.Logs.Entries, entry => entry.Level >= LogLevel.Error && entry.EventId.Name != "UnexpectedFailure");
    }

    [Fact]
    public void The_global_body_limit_is_the_api_option()
    {
        var kestrel = Api.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;

        Assert.Equal(2048, kestrel.Limits.MaxRequestBodySize);
    }

    [Fact]
    public void Binding_failures_reach_the_exception_handler()
    {
        Assert.True(Api.Services.GetRequiredService<IOptions<RouteHandlerOptions>>().Value.ThrowOnBadRequest);
    }

    [Fact]
    public void The_http_json_options_are_the_strict_ones()
    {
        var json = Api.Services.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;

        Assert.Equal(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow, json.UnmappedMemberHandling);
        Assert.False(json.AllowDuplicateProperties);
    }

    // Stands in for a bug in the engine: authorization of one caller fails with a message that must never leave.
    private sealed class FailingForCrash : AuthorizationHandler<DenyAnonymousAuthorizationRequirement>
    {
        protected override Task HandleRequirementAsync(
            AuthorizationHandlerContext context, DenyAnonymousAuthorizationRequirement requirement) =>
            context.User.FindFirst("sub")?.Value switch
            {
                Crash => throw new InvalidOperationException("Host=db;Password=secret"),
                "bad400" => throw Refused(400),
                "big413" => throw Refused(413),
                "media415" => throw Refused(415),
                _ => Task.CompletedTask,
            };

        private static Microsoft.AspNetCore.Http.BadHttpRequestException Refused(int status) => new(
            "Failed to read parameter \"StartRequest request\" from the request body as JSON: {\"password\":\"hunter2\"}", status);
    }
}
