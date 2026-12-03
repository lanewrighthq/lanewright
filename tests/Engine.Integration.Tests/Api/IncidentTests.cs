using System.Net;
using System.Text.Json;
using Engine.Api.Http;
using Engine.Api.Problems;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;

namespace Engine.Integration.Tests.Api;

public class IncidentTests(PostgresFixture fixture) : ApiTest(fixture)
{
    // The gateway has no flow for amount 5: the instance stops at an incident. Amount 2000 takes the flow to "high".
    private const string Start = "/process-definitions/p/start";

    private async Task<Guid> StartStuckAsync()
    {
        await DeployAsync(Processes.NoMatch);
        return await StartAnotherStuckAsync();
    }

    private async Task<Guid> StartAnotherStuckAsync()
    {
        using var service = Api.ClientAs(TestCaller.Service);
        return await service.StartInstanceAsync("p", """{"variables":{"amount":5}}""");
    }

    private static async Task<JsonElement> ListAsync(HttpClient client, string query = "") =>
        await (await client.GetAsync($"/incidents{query}", Ct)).JsonAsync();

    private static async Task RepairAsync(HttpClient admin, Guid instanceId)
    {
        var patch = await admin.SendJsonAsync(HttpMethod.Patch, $"/process-instances/{instanceId}/variables", """{"amount":2000}""");
        Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
    }

    [Fact]
    public async Task Admin_repairs_a_stuck_gateway()
    {
        var instanceId = await StartStuckAsync();
        using var admin = Api.ClientAs(TestCaller.Admin);

        var listed = await ListAsync(admin);

        var incident = Assert.Single(listed.GetProperty("items").EnumerateArray());
        Assert.Equal("NoMatchingCondition", incident.GetProperty("code").GetString());
        Assert.Equal(instanceId, incident.GetProperty("instanceId").GetGuid());
        Assert.Equal("x", incident.GetProperty("elementId").GetString());
        Assert.Equal(JsonValueKind.Null, incident.GetProperty("jobId").ValueKind);
        Assert.False(string.IsNullOrEmpty(incident.GetProperty("message").GetString()));
        Assert.Equal(JsonValueKind.Null, listed.GetProperty("nextPage").ValueKind);

        await RepairAsync(admin, instanceId);
        var retry = await admin.PostAsync($"/incidents/{incident.GetProperty("id").GetGuid()}/retry", content: null, Ct);

        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal(instanceId, (await retry.JsonAsync()).GetProperty("instanceId").GetGuid());
        Assert.Empty((await ListAsync(admin)).GetProperty("items").EnumerateArray());
        Assert.Equal(
            "high", await ScalarAsync<string>("SELECT element_id FROM user_task WHERE instance_id = @instanceId", new { instanceId }));
    }

    [Fact]
    public async Task Incidents_page_with_a_token()
    {
        await StartStuckAsync();
        await StartAnotherStuckAsync();
        using var admin = Api.ClientAs(TestCaller.Admin);

        var first = await ListAsync(admin, $"?{PageQuery.PageSizeName}=1");
        var next = first.GetProperty("nextPage").GetString();
        var second = await ListAsync(admin, $"?{PageQuery.PageSizeName}=1&{PageQuery.PageName}={Uri.EscapeDataString(next!)}");

        var firstItem = Assert.Single(first.GetProperty("items").EnumerateArray());
        var secondItem = Assert.Single(second.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextPage").ValueKind);
        Assert.NotEqual(firstItem.GetProperty("id").GetGuid(), secondItem.GetProperty("id").GetGuid());
    }

    [Theory]
    [InlineData($"?{PageQuery.PageSizeName}=0")]
    [InlineData($"?{PageQuery.PageName}=!!")]
    public async Task Bad_paging_is_400(string query)
    {
        using var admin = Api.ClientAs(TestCaller.Admin);

        await (await admin.GetAsync($"/incidents{query}", Ct)).AssertProblemAsync(400, ApiErrors.InvalidRequest);
    }

    [Fact]
    public async Task Other_tenants_do_not_see_or_retry_an_incident()
    {
        await StartStuckAsync();
        var id = await ScalarAsync<Guid>("SELECT id FROM incident");
        using var other = Api.ClientAs(TestCaller.Admin with { Tenant = "t2" });

        Assert.Empty((await ListAsync(other)).GetProperty("items").EnumerateArray());
        await (await other.PostAsync($"/incidents/{id}/retry", content: null, Ct)).AssertProblemAsync(404, ApiErrors.IncidentNotFound);
        Assert.Equal(1, await ScalarAsync<long>("SELECT count(*) FROM incident"));
    }

    [Theory]
    [InlineData("alice")]
    [InlineData("service")]
    public async Task Only_an_admin_may_list_or_retry(string who)
    {
        using var client = Api.ClientAs(who == "alice" ? TestCaller.Alice : TestCaller.Service);

        await (await client.GetAsync("/incidents", Ct)).AssertProblemAsync(403, ApiErrors.Forbidden);
        await (await client.PostAsync($"/incidents/{Guid.NewGuid()}/retry", content: null, Ct)).AssertProblemAsync(403, ApiErrors.Forbidden);
    }

    [Fact]
    public async Task Retrying_twice_is_404()
    {
        var instanceId = await StartStuckAsync();
        using var admin = Api.ClientAs(TestCaller.Admin);
        var id = await ScalarAsync<Guid>("SELECT id FROM incident");
        await RepairAsync(admin, instanceId);

        var first = await admin.PostAsync($"/incidents/{id}/retry", content: null, Ct);
        var second = await admin.PostAsync($"/incidents/{id}/retry", content: null, Ct);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        await second.AssertProblemAsync(404, ApiErrors.IncidentNotFound);
    }

    [Fact]
    public async Task Keyed_retry_replays()
    {
        var instanceId = await StartStuckAsync();
        using var admin = Api.ClientAs(TestCaller.Admin);
        var id = await ScalarAsync<Guid>("SELECT id FROM incident");
        await RepairAsync(admin, instanceId);
        var path = $"/incidents/{id}/retry";

        var first = await admin.SendJsonAsync(HttpMethod.Post, path, idempotencyKey: "r");
        var second = await admin.SendJsonAsync(HttpMethod.Post, path, idempotencyKey: "r");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, second.StatusCode));
        Assert.False(first.Headers.Contains(IdempotencyKey.ReplayedHeader));
        Assert.Equal("true", Assert.Single(second.Headers.GetValues(IdempotencyKey.ReplayedHeader)));
        Assert.Equal(await first.Content.ReadAsStringAsync(Ct), await second.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, await ScalarAsync<long>("SELECT count(*) FROM user_task"));
    }

    [Fact]
    public async Task Incident_routes_need_a_token_and_a_guid()
    {
        using var anonymous = Api.ClientAs(null);
        using var admin = Api.ClientAs(TestCaller.Admin);

        await (await anonymous.GetAsync("/incidents", Ct)).AssertProblemAsync(401, ApiErrors.Unauthenticated);
        await (await anonymous.PostAsync($"/incidents/{Guid.NewGuid()}/retry", content: null, Ct)).AssertProblemAsync(401, ApiErrors.Unauthenticated);
        await (await admin.PostAsync("/incidents/not-a-guid/retry", content: null, Ct)).AssertProblemAsync(404, ApiErrors.NotFound);
    }
}
