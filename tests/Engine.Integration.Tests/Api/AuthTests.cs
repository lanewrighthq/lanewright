using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Engine.Api.Problems;
using Engine.Api.Telemetry;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Api;

public class AuthTests(PostgresFixture fixture) : ApiTest(fixture)
{
    private const string ChallengeDetail = "The token is missing, expired or not valid.";

    private static DateTimeOffset LongAgo => DateTimeOffset.UtcNow.AddMinutes(-10);

    [Fact]
    public async Task Anonymous_request_is_401_with_a_challenge()
    {
        using var client = Api.ClientAs(null);

        var response = await client.GetAsync("/me", Ct);

        var problem = await response.AssertProblemAsync(401, ApiErrors.Unauthenticated);
        Assert.Equal(ChallengeDetail, problem.Detail);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).ToString());
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("other-key")]
    [InlineData("other-audience")]
    [InlineData("malformed")]
    public async Task Unusable_token_is_401(string kind)
    {
        // The default clock skew of five minutes still applies, so the expired token ended ten minutes ago (G10).
        var token = kind switch
        {
            "expired" => TestTokens.Issue(TestCaller.Alice, LongAgo),
            "other-key" => TestTokens.Issue(TestCaller.Alice, signWith: TestTokens.NewKey()),
            "other-audience" => TestTokens.Issue(TestCaller.Alice, audience: "another-api"),
            _ => "not-a-token",
        };
        using var client = Api.ClientAs(null);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        var response = await client.GetAsync("/me", Ct);

        var problem = await response.AssertProblemAsync(401, ApiErrors.Unauthenticated);
        Assert.Equal(ChallengeDetail, problem.Detail);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).ToString());
        Assert.DoesNotContain(Api.Logs.Entries, entry => entry.Message.Contains(token, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Another_scheme_is_401()
    {
        using var client = Api.ClientAs(null);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Basic", "YWxpY2U6c2VjcmV0");

        var response = await client.GetAsync("/me", Ct);

        await response.AssertProblemAsync(401, ApiErrors.Unauthenticated);
    }

    [Fact]
    public async Task Me_returns_the_resolved_caller()
    {
        using var client = Api.ClientAs(TestCaller.Alice);

        var response = await client.GetAsync("/me", Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        var root = body.RootElement;
        Assert.Equal(["groups", "roles", "tenantId", "userId"], root.EnumerateObject().Select(m => m.Name).Order(StringComparer.Ordinal));
        Assert.Equal("t1", root.GetProperty("tenantId").GetString());
        Assert.Equal("alice", root.GetProperty("userId").GetString());
        Assert.Equal(["hr"], root.GetProperty("groups").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(0, root.GetProperty("roles").GetArrayLength());
    }

    [Fact]
    public async Task Me_lists_the_roles_of_the_token()
    {
        var caller = new TestCaller("ops-1", Roles: ["engine-service", "engine-admin"], Groups: ["b", "a"]);
        using var client = Api.ClientAs(caller);

        using var body = JsonDocument.Parse(await client.GetStringAsync("/me", Ct));

        Assert.Equal(
            ["engine-admin", "engine-service"], body.RootElement.GetProperty("roles").EnumerateArray().Select(item => item.GetString()));
        Assert.Equal(["a", "b"], body.RootElement.GetProperty("groups").EnumerateArray().Select(item => item.GetString()));
    }

    [Fact]
    public async Task Token_without_tenant_is_the_default_tenant()
    {
        using var client = Api.ClientAs(TestCaller.Alice with { Tenant = null });

        using var body = JsonDocument.Parse(await client.GetStringAsync("/me", Ct));

        Assert.Equal("default", body.RootElement.GetProperty("tenantId").GetString());
    }

    [Theory]
    [MemberData(nameof(UnusableClaims.Rows), MemberType = typeof(UnusableClaims))]
    public async Task Unusable_identity_claims_are_403(string claim, string? value)
    {
        var caller = claim switch
        {
            "tenant" => TestCaller.Alice with { Tenant = value },
            "sub" => TestCaller.Alice with { Subject = value },
            _ => TestCaller.Alice with { Groups = [value!] },
        };
        using var client = Api.ClientAs(caller);

        var response = await client.GetAsync("/me", Ct);

        var problem = await response.AssertProblemAsync(403, ApiErrors.InvalidIdentity);
        Assert.Contains($"'{claim}'", problem.Detail, StringComparison.Ordinal);
        Assert.Empty(Api.Logs.Named("UnexpectedFailure"));
    }

    [Fact]
    public async Task Unknown_path_is_a_problem()
    {
        using var client = Api.ClientAs(TestCaller.Alice);

        var response = await client.GetAsync("/no-such-path", Ct);

        await response.AssertProblemAsync(404, ApiErrors.NotFound);
    }

    [Fact]
    public async Task Wrong_method_is_a_problem()
    {
        using var client = Api.ClientAs(TestCaller.Alice);

        var response = await client.PostAsync("/me", null, Ct);

        await response.AssertProblemAsync(405, ApiErrors.MethodNotAllowed);
    }

    // Error bodies ignore content negotiation (Q8): a client that accepts no JSON still gets the problem, counted once.
    [Theory]
    [InlineData("*/*")]
    [InlineData("application/json")]
    [InlineData("application/problem+json")]
    [InlineData("text/html, */*;q=0.8")]
    [InlineData("text/xml")]
    [InlineData("text/html")]
    [InlineData("image/png")]
    public async Task Problems_are_written_whatever_the_accept_header_says(string accept)
    {
        using var metrics = new MetricRecorder(Api.Services.GetRequiredService<ApiMetrics>().Meter);
        using var client = Api.ClientAs(null);
        client.DefaultRequestHeaders.Accept.ParseAdd(accept);

        var response = await client.GetAsync("/me", Ct);

        await response.AssertProblemAsync(401, ApiErrors.Unauthenticated);
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).ToString());
        Assert.Equal(1, metrics.Sum("engine.api.problems", ("code", ApiErrors.Unauthenticated), ("status", 401)));
        Assert.Single(metrics.Measurements);
    }

    [Theory]
    [InlineData("GET", "/no-such-path", 404, "not-found")]
    [InlineData("POST", "/me", 405, "method-not-allowed")]
    public async Task Status_page_problems_are_written_for_a_client_that_accepts_only_xml(
        string method, string path, int status, string code)
    {
        using var metrics = new MetricRecorder(Api.Services.GetRequiredService<ApiMetrics>().Meter);
        using var client = Api.ClientAs(TestCaller.Alice);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        request.Headers.Accept.ParseAdd("text/xml");

        var response = await client.SendAsync(request, Ct);

        await response.AssertProblemAsync(status, code);
        Assert.Equal(1, metrics.Sum("engine.api.problems", ("code", code), ("status", status)));
        Assert.Single(metrics.Measurements);
    }

    [Theory]
    [InlineData("/health/live")]
    [InlineData("/health/ready")]
    [InlineData("/health")]
    public async Task Health_stays_anonymous(string path)
    {
        using var client = Api.ClientAs(null);

        var response = await client.GetAsync(path, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Problems_are_counted_by_code()
    {
        using var metrics = new MetricRecorder(Api.Services.GetRequiredService<ApiMetrics>().Meter);
        using var client = Api.ClientAs(null);

        var response = await client.GetAsync("/me", Ct);

        await response.AssertProblemAsync(401, ApiErrors.Unauthenticated);
        Assert.Equal(1, metrics.Sum("engine.api.problems", ("code", ApiErrors.Unauthenticated), ("status", 401)));
        Assert.Single(metrics.Measurements);
    }

    [Fact]
    public async Task A_problem_of_the_status_pages_is_counted_too()
    {
        using var metrics = new MetricRecorder(Api.Services.GetRequiredService<ApiMetrics>().Meter);
        using var client = Api.ClientAs(TestCaller.Alice);

        await client.GetAsync("/no-such-path", Ct);
        await client.GetAsync("/me", Ct);

        Assert.Equal(1, metrics.Sum("engine.api.problems", ("code", ApiErrors.NotFound), ("status", 404)));
        Assert.Single(metrics.Measurements);
    }
}
