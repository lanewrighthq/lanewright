using System.Net;
using System.Text.Json;
using Engine.Api.Problems;
using Engine.Api;
using Engine.Api.Contracts;
using Engine.Api.Http;
using Engine.Api.Telemetry;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Api;

/// <summary>Whole stories told through the API, each caller with the role it has in life.</summary>
public class ApiScenarioTests(PostgresFixture fixture) : ApiTest(fixture)
{
    private const string Process = "p";
    private const string Stuck = "stuck";

    private static string AssigneeQuery(string user) => $"/tasks?{TaskFilter.AssigneeName}={user}";

    private static JsonElement.ArrayEnumerator Items(JsonElement page) => page.GetProperty("items").EnumerateArray();

    [Fact]
    public async Task Leave_request_end_to_end()
    {
        using var service = Api.ClientAs(TestCaller.Service);
        using var alice = Api.ClientAs(TestCaller.Alice);
        await DeployAsync(Processes.UserTask, Process);

        var instanceId = await service.StartInstanceAsync(Process, """{"variables":{"initiator":"alice"}}""");
        var listed = await (await alice.GetAsync(AssigneeQuery("alice"), Ct)).JsonAsync();
        var task = Assert.Single(Items(listed));
        Assert.Equal(instanceId, task.GetProperty("instanceId").GetGuid());
        var completed = await alice.SendJsonAsync(
            HttpMethod.Post, $"/tasks/{task.GetProperty("id").GetGuid()}/complete", """{"variables":{"approved":true}}""");

        Assert.Equal(HttpStatusCode.OK, completed.StatusCode);
        var instance = await (await service.GetAsync($"/process-instances/{instanceId}", Ct)).JsonAsync();
        Assert.Equal("Completed", instance.GetProperty("status").GetString());
        Assert.Empty(Items(await (await alice.GetAsync(AssigneeQuery("alice"), Ct)).JsonAsync()));
        // The history reaches the read model by the outbox.
        await Api.DispatchHistoryAsync(Ct);
        var history = await (await service.GetAsync(
            $"/process-instances/{instanceId}/history?{PageQuery.PageSizeName}={new ApiOptions().MaxPageSize}", Ct)).JsonAsync();
        var entries = Items(history).ToList();
        Assert.Equal(JsonValueKind.Null, history.GetProperty("nextPage").ValueKind);
        var done = Assert.Single(entries, entry => entry.GetProperty("kind").GetString() == "UserTaskCompleted");
        Assert.Equal("alice", done.GetProperty("data").GetProperty("completedBy").GetString());
        Assert.Equal("InstanceEnded", entries[^1].GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Tenants_are_isolated()
    {
        using var service = Api.ClientAs(TestCaller.Service);
        using var alice = Api.ClientAs(TestCaller.Alice);
        using var admin = Api.ClientAs(TestCaller.Admin);
        await DeployAsync(Processes.UserTask, Process);
        await DeployAsync(Processes.NoMatch, Stuck);
        var instanceId = await service.StartInstanceAsync(Process, """{"variables":{"initiator":"alice"}}""");
        await service.StartInstanceAsync(Stuck, """{"variables":{"amount":5}}""");
        var taskId = Assert.Single(Items(await (await alice.GetAsync(AssigneeQuery("alice"), Ct)).JsonAsync())).GetProperty("id").GetGuid();
        var incidentId = Assert.Single(Items(await (await admin.GetAsync("/incidents", Ct)).JsonAsync())).GetProperty("id").GetGuid();

        using var otherDeployer = Api.ClientAs(TestCaller.Deployer with { Tenant = TestCaller.OtherTenant });
        using var otherService = Api.ClientAs(TestCaller.Service with { Tenant = TestCaller.OtherTenant });
        using var otherAdmin = Api.ClientAs(TestCaller.Admin with { Tenant = TestCaller.OtherTenant });
        using var otherAlice = Api.ClientAs(TestCaller.AliceInOtherTenant);

        // The tenant comes from the token: the other tenant has no definition, instance, task or incident of the first.
        await (await otherService.SendJsonAsync(HttpMethod.Post, $"/process-definitions/{Process}/start", "{}"))
            .AssertProblemAsync(404, ApiErrors.DefinitionNotFound);
        await (await otherService.GetAsync($"/process-definitions/{Process}", Ct)).AssertProblemAsync(404, ApiErrors.DefinitionNotFound);
        await (await otherService.GetAsync($"/process-definitions/{Process}/xml", Ct)).AssertProblemAsync(404, ApiErrors.DefinitionNotFound);
        await (await otherService.GetAsync($"/process-instances/{instanceId}", Ct)).AssertProblemAsync(404, ApiErrors.InstanceNotFound);
        await (await otherService.GetAsync($"/process-instances/{instanceId}/history", Ct)).AssertProblemAsync(404, ApiErrors.InstanceNotFound);
        await (await otherAdmin.SendJsonAsync(HttpMethod.Post, $"/process-instances/{instanceId}/cancel", """{"reason":"r"}"""))
            .AssertProblemAsync(404, ApiErrors.InstanceNotFound);
        await (await otherAdmin.SendJsonAsync(HttpMethod.Patch, $"/process-instances/{instanceId}/variables", """{"a":1}"""))
            .AssertProblemAsync(404, ApiErrors.InstanceNotFound);
        Assert.Empty(Items(await (await otherAlice.GetAsync(AssigneeQuery("alice"), Ct)).JsonAsync()));
        Assert.Empty(Items(await (await otherAlice.GetAsync($"/tasks?{TaskFilter.CandidateGroupName}=hr", Ct)).JsonAsync()));
        await (await otherAlice.PostAsync($"/tasks/{taskId}/claim", content: null, Ct)).AssertProblemAsync(404, ApiErrors.TaskNotFound);
        await (await otherAlice.SendJsonAsync(HttpMethod.Post, $"/tasks/{taskId}/complete", "{}")).AssertProblemAsync(404, ApiErrors.TaskNotFound);
        Assert.Empty(Items(await (await otherAdmin.GetAsync("/incidents", Ct)).JsonAsync()));
        await (await otherAdmin.PostAsync($"/incidents/{incidentId}/retry", content: null, Ct)).AssertProblemAsync(404, ApiErrors.IncidentNotFound);

        // Nothing of the first tenant changed, and the other one has versions of its own.
        Assert.Single(Items(await (await alice.GetAsync(AssigneeQuery("alice"), Ct)).JsonAsync()));
        Assert.Single(Items(await (await admin.GetAsync("/incidents", Ct)).JsonAsync()));
        Assert.Equal("Active", (await (await service.GetAsync($"/process-instances/{instanceId}", Ct)).JsonAsync()).GetProperty("status").GetString());
        var deployed = await otherDeployer.DeployAsync(Processes.UserTask, Process);
        Assert.Equal(HttpStatusCode.Created, deployed.StatusCode);
        Assert.Equal(1, (await deployed.JsonAsync()).GetProperty("version").GetInt32());
    }

    [Fact]
    public async Task Each_refusal_is_counted_once()
    {
        using var deployer = Api.ClientAs(TestCaller.Deployer);
        using var service = Api.ClientAs(TestCaller.Service);
        using var alice = Api.ClientAs(TestCaller.Alice);
        using var metrics = new MetricRecorder(Api.Services.GetRequiredService<ApiMetrics>().Meter);

        await (await deployer.DeployBytesAsync([])).AssertProblemAsync(422, ApiErrors.InvalidDefinition);
        await (await service.GetAsync($"/process-instances/{Guid.NewGuid()}", Ct)).AssertProblemAsync(404, ApiErrors.InstanceNotFound);
        await (await alice.GetAsync("/incidents", Ct)).AssertProblemAsync(403, ApiErrors.Forbidden);

        Assert.Equal(1, metrics.Sum("engine.api.problems", ("code", ApiErrors.InvalidDefinition), ("status", 422)));
        Assert.Equal(1, metrics.Sum("engine.api.problems", ("code", ApiErrors.InstanceNotFound), ("status", 404)));
        Assert.Equal(1, metrics.Sum("engine.api.problems", ("code", ApiErrors.Forbidden), ("status", 403)));
        Assert.Equal(3, metrics.Of("engine.api.problems").Count);
    }
}
