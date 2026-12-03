using System.Text.Json;
using Engine.Api.Auth;
using Engine.Api.Contracts;
using Engine.Api.Endpoints;
using Engine.Api.Http;
using Engine.Api.Problems;
using Engine.Core.Tests.Modeler;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Authorization.Infrastructure;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Api;

/// <summary>
/// What the modeler's <c>engine-contract.json</c> says about the API (Plan 4, Task 4) is what the API is. The class
/// needs no database of its own, but the assembly's PostgreSQL fixture starts before any test of it (H9).
/// </summary>
public sealed class ModelerContractTests : IDisposable
{
    private readonly JsonDocument _contract = ModelerFiles.Contract();

    public void Dispose() => _contract.Dispose();

    private static JsonElement Written(object response)
    {
        var options = new JsonOptions();
        JsonSetup.Configure(options);
        return JsonSerializer.SerializeToElement(response, response.GetType(), options.SerializerOptions);
    }

    /// <summary>The name the contract gives to a member of a response the client reads.</summary>
    private static string Member(JsonElement section, string role) => section.GetProperty(role).GetString()!;

    [Fact]
    public void Api_paths_and_the_file_part_are_the_endpoints()
    {
        var api = _contract.RootElement.GetProperty("api");

        Assert.Equal(DeploymentEndpoints.Path, api.GetProperty("deployments").GetString());
        Assert.Equal(MeEndpoints.Path, api.GetProperty("me").GetString());
        Assert.Equal(DeploymentEndpoints.FileField, api.GetProperty("filePart").GetString());
        Assert.Equal(3, api.EnumerateObject().Count());
    }

    [Fact]
    public async Task Deploy_roles_are_the_deploy_policys()
    {
        using var services = new ServiceCollection().AddLogging().AddAuthorizationBuilder().AddEnginePolicies().Services.BuildServiceProvider();
        var policy = await services.GetRequiredService<IAuthorizationPolicyProvider>().GetPolicyAsync(EnginePolicies.Deploy);

        var allowed = Assert.Single(policy!.Requirements.OfType<RolesAuthorizationRequirement>()).AllowedRoles;

        Assert.Equal(allowed.Order(StringComparer.Ordinal), ModelerFiles.Strings(_contract.RootElement.GetProperty("deployRoles")).Order(StringComparer.Ordinal));
    }

    // The client reads these members by name; a rename on the API side would give a modeler that builds and fails at runtime.
    // Each member is read back with a value of its own, so a name that exists but means something else fails too.
    [Fact]
    public void Response_members_are_the_apis()
    {
        var members = _contract.RootElement.GetProperty("members");
        Assert.Equal(["caller", "deployment", "deploymentError", "problem"], members.EnumerateObject().Select(section => section.Name).Order(StringComparer.Ordinal).ToArray());

        var deployment = members.GetProperty("deployment");
        var deployed = Written(new DeploymentResponse(Guid.NewGuid(), "order-key", 7, true, []));
        Assert.Equal("order-key", deployed.GetProperty(Member(deployment, "key")).GetString());
        Assert.Equal(7, deployed.GetProperty(Member(deployment, "version")).GetInt32());
        Assert.True(deployed.GetProperty(Member(deployment, "isNewVersion")).GetBoolean());
        Assert.Equal(3, deployment.EnumerateObject().Count());

        var caller = members.GetProperty("caller");
        var identity = Written(new CallerResponse("tenant-1", "user-1", ["group-1"], ["engine-admin"]));
        Assert.Equal("user-1", identity.GetProperty(Member(caller, "userId")).GetString());
        Assert.Equal("tenant-1", identity.GetProperty(Member(caller, "tenantId")).GetString());
        Assert.Equal(["engine-admin"], ModelerFiles.Strings(identity.GetProperty(Member(caller, "roles"))));
        Assert.Equal(3, caller.EnumerateObject().Count());

        // An error that names no element is written as null, not left out: the client reads null as "no element".
        var error = members.GetProperty("deploymentError");
        var named = Written(new DeploymentErrorResponse("task-1", "MissingAttribute", "It needs a type."));
        Assert.Equal("task-1", named.GetProperty(Member(error, "elementId")).GetString());
        Assert.Equal("MissingAttribute", named.GetProperty(Member(error, "code")).GetString());
        Assert.Equal("It needs a type.", named.GetProperty(Member(error, "message")).GetString());
        var unnamed = Written(new DeploymentErrorResponse(null, "InvalidXml", "Not XML."));
        Assert.Equal(JsonValueKind.Null, unnamed.GetProperty(Member(error, "elementId")).ValueKind);
        Assert.Equal(3, error.EnumerateObject().Count());

        var problem = members.GetProperty("problem");
        Assert.Equal(ApiProblem.CodeMember, Member(problem, "code"));
        Assert.Equal(ApiProblem.TraceIdMember, Member(problem, "traceId"));
        Assert.Equal(DeploymentEndpoints.ErrorsMember, Member(problem, "errors"));
        Assert.Equal(3, problem.EnumerateObject().Count());
    }

    [Fact]
    public void Problem_codes_are_api_codes()
    {
        var codes = _contract.RootElement.GetProperty("problemCodes");

        Assert.All(codes.EnumerateObject(), code => Assert.Contains(code.Value.GetString(), ApiErrors.All));
        Assert.Equal(ApiErrors.InvalidDefinition, codes.GetProperty("invalidDefinition").GetString());
        Assert.Equal(ApiErrors.InvalidIdentity, codes.GetProperty("invalidIdentity").GetString());
        Assert.Equal(2, codes.EnumerateObject().Count());
    }
}
