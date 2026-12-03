using System.Net;
using System.Text.Json;
using Engine.Api.Contracts;
using Engine.Api.Http;
using Engine.Api.Problems;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;

namespace Engine.Integration.Tests.Api;

public class OpenApiTests(PostgresFixture fixture) : ApiTest(fixture)
{
    private const string DocumentPath = "/openapi/v1.json";

    private static readonly string[] Paths =
    [
        "/deployments",
        "/process-definitions/{key}",
        "/process-definitions/{key}/xml",
        "/process-definitions/{key}/start",
        "/process-instances/{id}",
        "/process-instances/{id}/history",
        "/process-instances/{id}/cancel",
        "/process-instances/{id}/variables",
        "/tasks",
        "/tasks/{id}/claim",
        "/tasks/{id}/complete",
        "/incidents",
        "/incidents/{id}/retry",
        "/me",
    ];

    // The commands that take an Idempotency-Key, by path and method.
    private static readonly (string Path, string Method)[] Commands =
    [
        ("/process-definitions/{key}/start", "post"),
        ("/process-instances/{id}/cancel", "post"),
        ("/process-instances/{id}/variables", "patch"),
        ("/tasks/{id}/complete", "post"),
        ("/incidents/{id}/retry", "post"),
    ];

    private async Task<JsonElement> DocumentAsync()
    {
        using var anonymous = Api.ClientAs(null);
        var response = await anonymous.GetAsync(DocumentPath, Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.JsonAsync();
    }

    private static IEnumerable<(string Path, string Method, JsonElement Operation)> Operations(JsonElement document) =>
        from path in document.GetProperty("paths").EnumerateObject()
        from operation in path.Value.EnumerateObject()
        select (path.Name, operation.Name, operation.Value);

    private static JsonElement Operation(JsonElement document, string path, string method) =>
        document.GetProperty("paths").GetProperty(path).GetProperty(method);

    private static string[] ParameterNames(JsonElement operation) => operation.TryGetProperty("parameters", out var parameters)
        ? [.. parameters.EnumerateArray().Select(parameter => parameter.GetProperty("name").GetString()!)]
        : [];

    // M9: the codes are spelled two ways, and a client reading them should know why.
    [Fact]
    public async Task The_document_says_which_codes_are_the_engines_own()
    {
        var info = (await DocumentAsync()).GetProperty("info");

        var description = info.GetProperty("description").GetString();
        Assert.Contains("kebab-case", description, StringComparison.Ordinal);
        Assert.Contains("PascalCase", description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Document_is_served_anonymously()
    {
        using var anonymous = Api.ClientAs(null);

        var response = await anonymous.GetAsync(DocumentPath, Ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var document = await response.JsonAsync();
        Assert.StartsWith("3.1", document.GetProperty("openapi").GetString(), StringComparison.Ordinal);
        var info = document.GetProperty("info");
        Assert.Equal("BPMN Engine API", info.GetProperty("title").GetString());
        Assert.Equal("v1", info.GetProperty("version").GetString());
    }

    [Fact]
    public async Task Only_the_document_is_anonymous()
    {
        using var anonymous = Api.ClientAs(null);

        await (await anonymous.GetAsync("/me", Ct)).AssertProblemAsync(401, ApiErrors.Unauthenticated);
        await (await anonymous.GetAsync("/openapi/v2.json", Ct)).AssertProblemAsync(401, ApiErrors.Unauthenticated);
    }

    [Fact]
    public async Task Document_lists_every_route()
    {
        var document = await DocumentAsync();

        var paths = document.GetProperty("paths").EnumerateObject().Select(path => path.Name);

        Assert.Equal(Paths.Order(StringComparer.Ordinal), paths.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Every_operation_has_an_id_security_and_problem_responses()
    {
        var document = await DocumentAsync();

        var operations = Operations(document).ToList();

        Assert.Equal(Paths.Length, operations.Count);
        Assert.Equal(operations.Count, operations.Select(o => o.Operation.GetProperty("operationId").GetString()).Distinct().Count());
        foreach (var (path, method, operation) in operations)
        {
            var where = $"{method} {path}";
            Assert.False(string.IsNullOrEmpty(operation.GetProperty("operationId").GetString()), where);
            var requirement = Assert.Single(operation.GetProperty("security").EnumerateArray());
            Assert.True(requirement.TryGetProperty("Bearer", out _), where);
            var responses = operation.GetProperty("responses");
            Assert.True(responses.TryGetProperty("401", out _), where);
            foreach (var response in responses.EnumerateObject().Where(r => int.Parse(r.Name, System.Globalization.CultureInfo.InvariantCulture) >= 400))
            {
                // The API's own writer always writes problem+json (Q8): the document says so, and nothing else.
                Assert.True(response.Value.TryGetProperty("content", out var content), $"{where} {response.Name}");
                Assert.Equal(["application/problem+json"], content.EnumerateObject().Select(media => media.Name));
            }
        }
    }

    [Fact]
    public async Task Commands_document_the_idempotency_key()
    {
        var document = await DocumentAsync();

        foreach (var (path, method) in Commands)
        {
            var header = Operation(document, path, method).GetProperty("parameters").EnumerateArray()
                .Single(parameter => parameter.GetProperty("name").GetString() == IdempotencyKey.Header);
            Assert.Equal("header", header.GetProperty("in").GetString());
            Assert.False(header.TryGetProperty("required", out var required) && required.GetBoolean(), $"{method} {path}");
            Assert.Equal(IdempotencyKey.Description, header.GetProperty("description").GetString());
            Assert.Contains("never on the body", header.GetProperty("description").GetString(), StringComparison.Ordinal);
        }

        var commands = Commands.Select(command => (command.Path, command.Method)).ToHashSet();
        foreach (var (_, _, operation) in Operations(document).Where(o => !commands.Contains((o.Path, o.Method))))
        {
            Assert.DoesNotContain(IdempotencyKey.Header, ParameterNames(operation));
        }
    }

    [Fact]
    public async Task List_operations_document_their_filters_and_paging_once()
    {
        var document = await DocumentAsync();

        Assert.Equal([TaskFilter.AssigneeName, TaskFilter.CandidateGroupName, PageQuery.PageName, PageQuery.PageSizeName], ParameterNames(Operation(document, "/tasks", "get")).Order(StringComparer.Ordinal));
        Assert.Equal([PageQuery.PageName, PageQuery.PageSizeName], ParameterNames(Operation(document, "/incidents", "get")).Order(StringComparer.Ordinal));
        Assert.Equal(["id", PageQuery.PageName, PageQuery.PageSizeName], ParameterNames(Operation(document, "/process-instances/{id}/history", "get")).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Bearer_scheme_is_declared()
    {
        var document = await DocumentAsync();

        var bearer = document.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");

        Assert.Equal("http", bearer.GetProperty("type").GetString());
        Assert.Equal("bearer", bearer.GetProperty("scheme").GetString());
        Assert.Equal("JWT", bearer.GetProperty("bearerFormat").GetString());
    }
}
