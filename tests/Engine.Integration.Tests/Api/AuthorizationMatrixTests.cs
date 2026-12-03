using System.Net;
using System.Text.RegularExpressions;
using Engine.Api.Problems;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Api;

/// <summary>
/// Who may call which endpoint (K61), over HTTP: the whole matrix comes from <see cref="Table"/>, and
/// <see cref="Matrix_covers_every_endpoint"/> checks that table against the endpoints the host really maps.
/// </summary>
public partial class AuthorizationMatrixTests(PostgresFixture fixture) : ApiTest(fixture)
{
    private const string Allowed = "allowed";

    // The ids of a row's path; every theory row gets its own random id, so an allowed call ends in a 404 or a 400.
    private const string KeyPlaceholder = "{key}";
    private const string IdPlaceholder = "{id}";
    private const string SelfPlaceholder = "{self}";

    // The endpoints of the host that are not the API's: no policy, the table lists them as open to everyone.
    private static readonly string[] OpenPrefixes = ["/health", "/openapi"];

    private static readonly Callers Everyone = Callers.Admin | Callers.Deployer | Callers.Service | Callers.User;

    // One row per endpoint; the callers the policy lets through. Anonymous is 401 on every row that does not list it.
    private static readonly Row[] Table =
    [
        new("POST", "/deployments", Callers.Admin | Callers.Deployer),
        new("GET", "/process-definitions/{key}", Callers.Admin | Callers.Deployer | Callers.Service),
        new("GET", "/process-definitions/{key}/xml", Callers.Admin | Callers.Deployer | Callers.Service),
        new("POST", "/process-definitions/{key}/start", Callers.Admin | Callers.Service),
        new("GET", "/process-instances/{id}", Callers.Admin | Callers.Service),
        new("GET", "/process-instances/{id}/history", Callers.Admin | Callers.Service),
        new("POST", "/process-instances/{id}/cancel", Callers.Admin),
        new("PATCH", "/process-instances/{id}/variables", Callers.Admin),
        new("GET", "/tasks?assignee={self}", Everyone),
        new("POST", "/tasks/{id}/claim", Everyone),
        new("POST", "/tasks/{id}/complete", Everyone),
        new("GET", "/incidents", Callers.Admin),
        new("POST", "/incidents/{id}/retry", Callers.Admin),
        new("GET", "/me", Everyone),
        new("GET", "/health/live", Everyone | Callers.Anonymous),
        new("GET", "/health/ready", Everyone | Callers.Anonymous),
        new("GET", "/health", Everyone | Callers.Anonymous),
        new("GET", "/openapi/v1.json", Everyone | Callers.Anonymous),
    ];

    /// <summary>Who calls: a token of a role, a token of no role (a user), or none.</summary>
    [Flags]
    private enum Callers
    {
        Admin = 1,
        Deployer = 2,
        Service = 4,
        User = 8,
        Anonymous = 16,
    }

    /// <summary>(method, path, caller name, <c>allowed</c> | <c>forbidden</c> | <c>unauthenticated</c>): every cell of the table.</summary>
    public static TheoryData<string, string, string, string> Matrix
    {
        get
        {
            var data = new TheoryData<string, string, string, string>();
            foreach (var row in Table)
            {
                foreach (var caller in Enum.GetValues<Callers>())
                {
                    data.Add(row.Method, row.Path, caller.ToString(), Expected(row, caller));
                }
            }

            return data;
        }
    }

    [GeneratedRegex(@"\{(\w+)(:[^}]*)?\}")]
    private static partial Regex Parameter();

    [Theory]
    [MemberData(nameof(Matrix))]
    public async Task Policy_decides_every_endpoint(string method, string path, string caller, string expected)
    {
        var who = CallerOf(Enum.Parse<Callers>(caller));
        using var client = Api.ClientAs(who);

        var response = await client.SendAsync(new HttpRequestMessage(new HttpMethod(method), Resolve(path, who)), Ct);

        switch (expected)
        {
            case ApiErrors.Forbidden:
                await response.AssertProblemAsync(403, ApiErrors.Forbidden);
                break;
            case ApiErrors.Unauthenticated:
                await response.AssertProblemAsync(401, ApiErrors.Unauthenticated);
                break;
            default:
                Assert.Equal(Allowed, expected);
                // The policy let it through: what the endpoint then answers (404, 400, 200) is not this test's question,
                // but a fault of the server would be.
                Assert.True(
                    response.StatusCode is not (HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden),
                    $"{method} {path} as {caller} was refused with {(int)response.StatusCode}.");
                if (!IsOpen(path))
                {
                    Assert.True((int)response.StatusCode < 500, $"{method} {path} as {caller} failed with {(int)response.StatusCode}.");
                }

                break;
        }
    }

    [Fact]
    public void Matrix_covers_every_endpoint()
    {
        var mapped = Api.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint => (endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? [])
                .Select(method => (Method: method, Path: Normalize(endpoint.RoutePattern.RawText!))))
            .Where(endpoint => !IsOpen(endpoint.Path))
            .ToHashSet();
        var listed = Table.Where(row => !IsOpen(row.Path)).Select(row => (row.Method, Path: Normalize(row.Path))).ToHashSet();

        Assert.NotEmpty(mapped);
        Assert.Empty(mapped.Except(listed));
        Assert.Empty(listed.Except(mapped));
        // No row is listed twice.
        Assert.Equal(Table.Length, Table.Select(row => (row.Method, row.Path)).Distinct().Count());
        // The endpoints of the host that are not the API's are listed as open to everyone.
        Assert.All(Table.Where(row => IsOpen(row.Path)), row => Assert.True(row.Allowed.HasFlag(Callers.Anonymous)));
    }

    private static string Expected(Row row, Callers caller) =>
        row.Allowed.HasFlag(caller) ? Allowed : caller == Callers.Anonymous ? ApiErrors.Unauthenticated : ApiErrors.Forbidden;

    private static TestCaller? CallerOf(Callers caller) => caller switch
    {
        Callers.Admin => TestCaller.Admin,
        Callers.Deployer => TestCaller.Deployer,
        Callers.Service => TestCaller.Service,
        Callers.User => TestCaller.Alice,
        Callers.Anonymous => null,
        _ => throw new ArgumentOutOfRangeException(nameof(caller), caller, "Not one caller."),
    };

    // The same path with random ids, and for a task list the caller's own id.
    private static string Resolve(string path, TestCaller? caller) => path
        .Replace(KeyPlaceholder, "p", StringComparison.Ordinal)
        .Replace(IdPlaceholder, Guid.NewGuid().ToString(), StringComparison.Ordinal)
        .Replace(SelfPlaceholder, caller?.Subject ?? "nobody", StringComparison.Ordinal);

    // A route template and a table path compare equal when only the constraints of their parameters (and a query) differ.
    private static string Normalize(string path) => Parameter().Replace(path.Split('?')[0], "{$1}");

    private static bool IsOpen(string path) => OpenPrefixes.Any(prefix => path.StartsWith(prefix, StringComparison.Ordinal));

    private sealed record Row(string Method, string Path, Callers Allowed);
}
