using System.Text.Json;
using Engine.Api.Auth;
using Engine.Api.Problems;
using Engine.Api.Telemetry;
using Engine.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Policy;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Api;

// No route refuses an authenticated caller yet (GET /me asks only for "authenticated"), so the forbid path is
// exercised on the handler itself; the authorization matrix of Task 8 shows it over HTTP.
public sealed class AuthorizationResultHandlerTests : IDisposable
{
    private readonly ServiceProvider _services;
    private readonly MetricRecorder _metrics;

    public AuthorizationResultHandlerTests()
    {
        var services = new ServiceCollection().AddLogging();
        ProblemWriter.AddEngineProblems(services);
        _services = services.BuildServiceProvider();
        _metrics = new MetricRecorder(_services.GetRequiredService<ApiMetrics>().Meter);
    }

    private static AuthorizationPolicy Policy => new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();

    public void Dispose()
    {
        _metrics.Dispose();
        _services.Dispose();
    }

    [Fact]
    public async Task A_forbidden_caller_gets_the_forbidden_problem_counted_once()
    {
        var body = new MemoryStream();
        var context = new DefaultHttpContext { RequestServices = _services };
        context.Response.Body = body;
        var nextCalled = false;

        await new ProblemAuthorizationResultHandler().HandleAsync(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            context,
            Policy,
            PolicyAuthorizationResult.Forbid());

        Assert.False(nextCalled);
        Assert.Equal(403, context.Response.StatusCode);
        body.Position = 0;
        using var document = JsonDocument.Parse(body);
        Assert.Equal("forbidden", document.RootElement.GetProperty("code").GetString());
        Assert.Equal(ProblemAuthorizationResultHandler.ForbiddenDetail, document.RootElement.GetProperty("detail").GetString());
        Assert.Equal(1, _metrics.Sum("engine.api.problems", ("code", "forbidden"), ("status", 403)));
        Assert.Single(_metrics.Measurements);
    }

    [Fact]
    public async Task A_successful_result_goes_on_to_the_endpoint()
    {
        var context = new DefaultHttpContext { RequestServices = _services };
        var nextCalled = false;

        await new ProblemAuthorizationResultHandler().HandleAsync(
            _ =>
            {
                nextCalled = true;
                return Task.CompletedTask;
            },
            context,
            Policy,
            PolicyAuthorizationResult.Success());

        Assert.True(nextCalled);
        Assert.Empty(_metrics.Measurements);
    }
}
