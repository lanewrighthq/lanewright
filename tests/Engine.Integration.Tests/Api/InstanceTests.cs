using System.Net;
using System.Text.Json;
using Engine.Api;
using Engine.Api.Http;
using Engine.Api.Problems;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.History;
using Engine.Persistence.Paging;
using Engine.Runtime;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Api;

public class InstanceTests(PostgresFixture fixture) : ApiTest(fixture)
{
    private const string Process = "p";
    private const string Start = "/process-definitions/p/start";

    // Computed rows (nesting depth, lengths) cannot be constants.
    public static TheoryData<string, string> UnusableVariables => new()
    {
        { """{"variables":{"a":1,"a":2}}""", "invalid-request" },
        { """{"variables":{"s":"\u0000"}}""", "invalid-variables" },
        { """{"variables":[1]}""", "invalid-request" },
        { $$"""{"variables":{{JsonSamples.Nested(40)}}}""", "invalid-request" },
    };

    public static TheoryData<string> UnusableKeys => new() { string.Empty, new string('k', 129) };

    public static TheoryData<string> BadReasons => new() { "{}", $$"""{"reason":"{{new string('r', 1001)}}"}""" };

    private Task<long> InstanceRowsAsync() => ScalarAsync<long>(
        "SELECT (SELECT count(*) FROM process_instance) + (SELECT count(*) FROM instance_summary)");

    private static async Task<JsonElement> GetAsync(HttpClient client, Guid id) =>
        await (await client.GetAsync($"/process-instances/{id}", Ct)).JsonAsync();

    [Theory]
    [InlineData("""{"businessKey":"b-1","variables":{"amount":5}}""", "b-1", """{"amount":5}""")]
    [InlineData(null, null, "{}")]
    [InlineData("""{"businessKey":null,"variables":null}""", null, "{}")]
    public async Task Start_is_201_with_a_location_and_a_server_id(string? body, string? businessKey, string variables)
    {
        await DeployAsync(Processes.TwoTasks);
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.SendJsonAsync(HttpMethod.Post, Start, body);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var id = (await response.JsonAsync()).GetProperty("instanceId").GetGuid();
        Assert.Equal($"/process-instances/{id}", response.Headers.Location?.OriginalString);
        Assert.False(response.Headers.Contains(IdempotencyKey.ReplayedHeader));
        var instance = await GetAsync(client, id);
        Assert.Equal(id, instance.GetProperty("id").GetGuid());
        Assert.Equal("p", instance.GetProperty("definitionKey").GetString());
        Assert.Equal(1, instance.GetProperty("definitionVersion").GetInt32());
        Assert.Equal("Active", instance.GetProperty("status").GetString());
        Assert.Equal(businessKey, instance.GetProperty("businessKey").GetString());
        Assert.Equal(variables, instance.GetProperty("variables").GetRawText());
        Assert.Equal(JsonValueKind.Null, instance.GetProperty("endedAt").ValueKind);
        Assert.True(instance.GetProperty("startedAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-5));
    }

    [Fact]
    public async Task An_ended_instance_has_no_variables()
    {
        await DeployAsync(Processes.StraightThrough);
        using var client = Api.ClientAs(TestCaller.Service);

        var id = await client.StartInstanceAsync(Process, """{"variables":{"a":1}}""");

        var instance = await GetAsync(client, id);
        Assert.Equal("Completed", instance.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, instance.GetProperty("endedAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, instance.GetProperty("variables").ValueKind);
    }

    [Fact]
    public async Task Start_body_with_an_instance_id_is_400()
    {
        await DeployAsync(Processes.TwoTasks);
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.SendJsonAsync(
            HttpMethod.Post, Start, """{"instanceId":"01930000-0000-7000-8000-000000000001","variables":{}}""");

        await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
        Assert.Equal(0, await InstanceRowsAsync());
    }

    [Fact]
    public async Task Keyed_start_replays_with_the_first_body()
    {
        await DeployAsync(Processes.TwoTasks);
        using var client = Api.ClientAs(TestCaller.Service);

        var first = await client.SendJsonAsync(HttpMethod.Post, Start, """{"variables":{"amount":1}}""", "k");
        var second = await client.SendJsonAsync(
            HttpMethod.Post, Start, """{"variables":{"amount":2},"businessKey":"x"}""", "k");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        Assert.False(first.Headers.Contains(IdempotencyKey.ReplayedHeader));
        Assert.Equal("true", Assert.Single(second.Headers.GetValues(IdempotencyKey.ReplayedHeader)));
        Assert.Equal(first.Headers.Location, second.Headers.Location);
        Assert.Equal(await first.Content.ReadAsStringAsync(Ct), await second.Content.ReadAsStringAsync(Ct));
        Assert.Equal(1, await ScalarAsync<long>("SELECT count(*) FROM process_instance"));
        var instance = await GetAsync(client, (await first.JsonAsync()).GetProperty("instanceId").GetGuid());
        Assert.Equal("""{"amount":1}""", instance.GetProperty("variables").GetRawText());
        Assert.Equal(JsonValueKind.Null, instance.GetProperty("businessKey").ValueKind);
    }

    [Fact]
    public async Task A_replayed_cancel_is_the_first_200()
    {
        await DeployAsync(Processes.TwoTasks);
        using var admin = Api.ClientAs(TestCaller.Admin);
        var id = await admin.StartInstanceAsync(Process);
        var path = $"/process-instances/{id}/cancel";

        var first = await admin.SendJsonAsync(HttpMethod.Post, path, """{"reason":"r"}""", "c");
        var second = await admin.SendJsonAsync(HttpMethod.Post, path, """{"reason":"other"}""", "c");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, second.StatusCode));
        Assert.Equal("true", Assert.Single(second.Headers.GetValues(IdempotencyKey.ReplayedHeader)));
        Assert.Equal(await first.Content.ReadAsStringAsync(Ct), await second.Content.ReadAsStringAsync(Ct));
    }

    [Fact]
    public async Task Key_reused_on_another_target_is_422()
    {
        await DeployAsync(Processes.TwoTasks);
        using var admin = Api.ClientAs(TestCaller.Admin);
        var id = await admin.StartInstanceAsync(Process, idempotencyKey: "k");

        var response = await admin.SendJsonAsync(HttpMethod.Post, $"/process-instances/{id}/cancel", """{"reason":"r"}""", "k");

        await response.AssertProblemAsync(422, ApiErrors.IdempotencyKeyReused);
        Assert.Equal("Active", (await GetAsync(admin, id)).GetProperty("status").GetString());
    }

    [Theory]
    [MemberData(nameof(UnusableKeys))]
    public async Task Unusable_key_is_400(string key)
    {
        await DeployAsync(Processes.TwoTasks);
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.SendJsonAsync(HttpMethod.Post, Start, "{}", key);

        await response.AssertProblemAsync(400, ApiErrors.InvalidInput);
        Assert.Equal(0, await InstanceRowsAsync());
    }

    [Fact]
    public async Task A_key_of_128_characters_is_usable()
    {
        await DeployAsync(Processes.TwoTasks);
        using var client = Api.ClientAs(TestCaller.Service);

        await client.StartInstanceAsync(Process, idempotencyKey: new string('k', 128));
    }

    [Theory]
    [MemberData(nameof(UnusableVariables))]
    public async Task Unusable_variables_are_400_and_store_nothing(string body, string code)
    {
        await DeployAsync(Processes.TwoTasks);
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.SendJsonAsync(HttpMethod.Post, Start, body);

        await response.AssertProblemAsync(400, code);
        Assert.Equal(0, await InstanceRowsAsync());
    }

    [Fact]
    public async Task Start_of_an_unknown_process_is_404()
    {
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.SendJsonAsync(HttpMethod.Post, "/process-definitions/nope/start", "{}");

        await response.AssertProblemAsync(404, ApiErrors.DefinitionNotFound);
    }

    [Fact]
    public async Task Start_of_a_timer_only_process_is_422()
    {
        await DeployAsync(Processes.TimerStart("<timeDuration>PT10M</timeDuration>"));
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.SendJsonAsync(HttpMethod.Post, Start, "{}");

        await response.AssertProblemAsync(422, ApiErrors.UnknownStartEvent);
        Assert.Equal(0, await InstanceRowsAsync());
    }

    [Fact]
    public async Task Cancel_ends_the_instance_and_a_second_cancel_is_409()
    {
        await DeployAsync(Processes.TwoTasks);
        using var admin = Api.ClientAs(TestCaller.Admin);
        var id = await admin.StartInstanceAsync(Process);
        var path = $"/process-instances/{id}/cancel";

        var cancelled = await admin.SendJsonAsync(HttpMethod.Post, path, """{"reason":"customer withdrew"}""");

        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
        Assert.Equal(id, (await cancelled.JsonAsync()).GetProperty("instanceId").GetGuid());
        var instance = await GetAsync(admin, id);
        Assert.Equal("Cancelled", instance.GetProperty("status").GetString());
        Assert.NotEqual(JsonValueKind.Null, instance.GetProperty("endedAt").ValueKind);
        var again = await admin.SendJsonAsync(HttpMethod.Post, path, """{"reason":"again"}""");
        await again.AssertProblemAsync(409, ApiErrors.InstanceNotActive);
    }

    [Theory]
    [MemberData(nameof(BadReasons))]
    public async Task Cancel_needs_a_reason_within_the_cap(string body)
    {
        await DeployAsync(Processes.TwoTasks);
        using var admin = Api.ClientAs(TestCaller.Admin);
        var id = await admin.StartInstanceAsync(Process);

        var response = await admin.SendJsonAsync(HttpMethod.Post, $"/process-instances/{id}/cancel", body);

        var problem = await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
        Assert.True(problem.Raw.GetProperty("errors").TryGetProperty("reason", out _));
        Assert.Equal("Active", (await GetAsync(admin, id)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Cancel_without_a_body_is_400()
    {
        await DeployAsync(Processes.TwoTasks);
        using var admin = Api.ClientAs(TestCaller.Admin);
        var id = await admin.StartInstanceAsync(Process);

        var response = await admin.SendJsonAsync(HttpMethod.Post, $"/process-instances/{id}/cancel");

        await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
    }

    [Fact]
    public async Task Json_body_over_the_limit_is_413()
    {
        await DeployAsync(Processes.TwoTasks);
        using var client = Api.ClientAs(TestCaller.Service);
        // Over the default Api:MaxRequestBodyBytes (1 MiB), which Kestrel enforces while the body is read.
        var body = $$"""{"variables":{"big":"{{new string('x', (int)new ApiOptions().MaxRequestBodyBytes + 1)}}"} }""";

        var response = await client.SendJsonAsync(HttpMethod.Post, Start, body);

        await response.AssertProblemAsync(413, ApiErrors.RequestTooLarge);
        Assert.Equal(0, await InstanceRowsAsync());
    }

    [Fact]
    public async Task Patch_merges_top_level_variables()
    {
        await DeployAsync(Processes.TwoTasks);
        using var admin = Api.ClientAs(TestCaller.Admin);
        var id = await admin.StartInstanceAsync(Process, """{"variables":{"a":1,"b":1}}""");

        var response = await admin.SendJsonAsync(HttpMethod.Patch, $"/process-instances/{id}/variables", """{"b":2}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, (await response.JsonAsync()).GetProperty("instanceId").GetGuid());
        Assert.Equal("""{"a":1,"b":2}""", (await GetAsync(admin, id)).GetProperty("variables").GetRawText());
    }

    [Fact]
    public async Task Patch_with_an_empty_object_is_200_and_stores_nothing()
    {
        await DeployAsync(Processes.TwoTasks);
        using var admin = Api.ClientAs(TestCaller.Admin);
        var id = await admin.StartInstanceAsync(Process, """{"variables":{"a":1}}""");

        var response = await admin.SendJsonAsync(HttpMethod.Patch, $"/process-instances/{id}/variables", "{}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(id, (await response.JsonAsync()).GetProperty("instanceId").GetGuid());
        Assert.Equal("""{"a":1}""", (await GetAsync(admin, id)).GetProperty("variables").GetRawText());
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[1]")]
    [InlineData("\"text\"")]
    [InlineData("7")]
    [InlineData(null)]
    public async Task Patch_needs_a_json_object(string? body)
    {
        await DeployAsync(Processes.TwoTasks);
        using var admin = Api.ClientAs(TestCaller.Admin);
        var id = await admin.StartInstanceAsync(Process, """{"variables":{"a":1}}""");

        var response = await admin.SendJsonAsync(HttpMethod.Patch, $"/process-instances/{id}/variables", body);

        var problem = await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
        Assert.Equal("The body must be a JSON object.", problem.Detail);
        Assert.Equal("""{"a":1}""", (await GetAsync(admin, id)).GetProperty("variables").GetRawText());
        Assert.Empty(Api.Logs.Named("UnexpectedFailure"));
    }

    [Fact]
    public async Task Patch_that_outgrows_the_state_cap_is_422()
    {
        await DeployAsync(Processes.TwoTasks);
        using var admin = Api.ClientAs(TestCaller.Admin);
        var id = await admin.StartInstanceAsync(Process, """{"variables":{"a":1}}""");
        var big = $$"""{"big":"{{new string('x', 300_000)}}"}""";

        var response = await admin.SendJsonAsync(HttpMethod.Patch, $"/process-instances/{id}/variables", big);

        await response.AssertProblemAsync(422, ApiErrors.StateTooLarge);
        Assert.Equal("""{"a":1}""", (await GetAsync(admin, id)).GetProperty("variables").GetRawText());
    }

    [Theory]
    [InlineData("GET", "")]
    [InlineData("POST", "/cancel")]
    [InlineData("PATCH", "/variables")]
    public async Task Unknown_instance_is_404(string method, string suffix)
    {
        using var admin = Api.ClientAs(TestCaller.Admin);
        var body = method switch
        {
            "POST" => """{"reason":"r"}""",
            "PATCH" => """{"a":1}""",
            _ => null,
        };

        var response = await admin.SendJsonAsync(new HttpMethod(method), $"/process-instances/{Guid.NewGuid()}{suffix}", body);

        await response.AssertProblemAsync(404, ApiErrors.InstanceNotFound);
    }

    [Fact]
    public async Task Other_tenant_cannot_see_or_change_the_instance()
    {
        await DeployAsync(Processes.TwoTasks);
        using var admin = Api.ClientAs(TestCaller.Admin);
        var id = await admin.StartInstanceAsync(Process);
        using var other = Api.ClientAs(TestCaller.Admin with { Tenant = "t2" });

        await (await other.GetAsync($"/process-instances/{id}", Ct)).AssertProblemAsync(404, ApiErrors.InstanceNotFound);
        await (await other.GetAsync($"/process-instances/{id}/history", Ct)).AssertProblemAsync(404, ApiErrors.InstanceNotFound);
        await (await other.SendJsonAsync(HttpMethod.Post, $"/process-instances/{id}/cancel", """{"reason":"r"}"""))
            .AssertProblemAsync(404, ApiErrors.InstanceNotFound);
        await (await other.SendJsonAsync(HttpMethod.Patch, $"/process-instances/{id}/variables", """{"a":1}"""))
            .AssertProblemAsync(404, ApiErrors.InstanceNotFound);
        Assert.Equal("Active", (await GetAsync(admin, id)).GetProperty("status").GetString());
    }

    [Fact]
    public async Task Cancel_and_patch_are_for_admins_only()
    {
        using var service = Api.ClientAs(TestCaller.Service);
        using var alice = Api.ClientAs(TestCaller.Alice);
        var id = Guid.NewGuid();

        await (await service.SendJsonAsync(HttpMethod.Post, $"/process-instances/{id}/cancel", """{"reason":"r"}"""))
            .AssertProblemAsync(403, ApiErrors.Forbidden);
        await (await service.SendJsonAsync(HttpMethod.Patch, $"/process-instances/{id}/variables", "{}"))
            .AssertProblemAsync(403, ApiErrors.Forbidden);
        await (await alice.GetAsync($"/process-instances/{id}", Ct)).AssertProblemAsync(403, ApiErrors.Forbidden);
    }

    [Fact]
    public async Task History_is_paged()
    {
        await DeployAsync(Processes.UserTask);
        using var client = Api.ClientAs(TestCaller.Service);
        var id = await client.StartInstanceAsync(Process, """{"variables":{"initiator":"ali"}}""");
        var task = Assert.Single(await QueryAsync<Guid>("SELECT id FROM user_task"));
        await Api.Services.GetRequiredService<IProcessEngine>()
            .CompleteUserTaskAsync(RuntimeHarness.Tenant, task, new() { ["approved"] = true }, "ali", ct: Ct);
        await Api.DispatchHistoryAsync(Ct);
        var expected = (await Api.Services.GetRequiredService<HistoryStore>().ReadAsync(RuntimeHarness.Tenant, id, Ct))
            .Select(entry => entry.Kind).ToList();

        var kinds = new List<string>();
        var pages = 0;
        var path = $"/process-instances/{id}/history?{PageQuery.PageSizeName}=2";
        string? next;
        do
        {
            var page = await (await client.GetAsync(path, Ct)).JsonAsync();
            kinds.AddRange(page.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("kind").GetString()!));
            next = page.GetProperty("nextPage").GetString();
            path = $"/process-instances/{id}/history?{PageQuery.PageSizeName}=2&{PageQuery.PageName}={Uri.EscapeDataString(next ?? string.Empty)}";
            pages++;
        }
        while (next is not null && pages < 20);

        Assert.Equal(expected, kinds);
        Assert.Equal(6, pages);
    }

    [Fact]
    public async Task History_entries_carry_their_place_and_data()
    {
        await DeployAsync(Processes.TwoTasks);
        using var client = Api.ClientAs(TestCaller.Service);
        var id = await client.StartInstanceAsync(Process, """{"variables":{"a":1},"businessKey":"bk"}""");
        await Api.DispatchHistoryAsync(Ct);

        var page = await (await client.GetAsync($"/process-instances/{id}/history", Ct)).JsonAsync();

        var first = page.GetProperty("items")[0];
        Assert.Equal(
            (1, 0, "InstanceStarted"),
            (first.GetProperty("instanceVersion").GetInt32(), first.GetProperty("ordinal").GetInt32(), first.GetProperty("kind").GetString()));
        Assert.Equal("bk", first.GetProperty("data").GetProperty("businessKey").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("elementId").ValueKind);
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextPage").ValueKind);
    }

    [Fact]
    public async Task History_of_an_instance_with_nothing_dispatched_is_an_empty_page()
    {
        await DeployAsync(Processes.TwoTasks);
        using var client = Api.ClientAs(TestCaller.Service);
        var id = await client.StartInstanceAsync(Process);

        var page = await (await client.GetAsync($"/process-instances/{id}/history", Ct)).JsonAsync();

        Assert.Equal(0, page.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("nextPage").ValueKind);
    }

    [Theory]
    [InlineData($"?{PageQuery.PageName}=not-a-token", "The page token is not valid.")]
    [InlineData($"?{PageQuery.PageName}=", "The page token is not valid.")]
    [InlineData($"?{PageQuery.PageName}=e30", "The page token is not valid.")]
    [InlineData($"?{PageQuery.PageName}=bnVsbA", "The page token is not valid.")]
    [InlineData($"?{PageQuery.PageName}=eyJJbnN0YW5jZVZlcnNpb24iOjEsIk9yZGluYWwiOjAsIk90aGVyIjoxfQ", "The page token is not valid.")]
    [InlineData($"?{PageQuery.PageName}=eyJJbnN0YW5jZVZlcnNpb24iOiJ4IiwiT3JkaW5hbCI6MH0", "The page token is not valid.")]
    [InlineData($"?{PageQuery.PageName}=abcde", "The page token is not valid.")]
    [InlineData($"?{PageQuery.PageSizeName}=0", "errors")]
    [InlineData($"?{PageQuery.PageSizeName}=-3", "errors")]
    [InlineData($"?{PageQuery.PageSizeName}=201", "The page size must be between 1 and 200.")]
    [InlineData($"?{PageQuery.PageSizeName}=abc", null)]
    public async Task Bad_paging_is_400(string query, string? detail)
    {
        await DeployAsync(Processes.TwoTasks);
        using var client = Api.ClientAs(TestCaller.Service);
        var id = await client.StartInstanceAsync(Process);

        var response = await client.GetAsync($"/process-instances/{id}/history{query}", Ct);

        var problem = await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
        if (detail == "errors")
        {
            // The [Range] attribute of PageQuery ran: the problem names the member the client wrote.
            Assert.True(problem.Raw.GetProperty("errors").TryGetProperty(PageQuery.PageSizeName, out _));
        }
        else if (detail is not null)
        {
            Assert.Equal(detail, problem.Detail);
        }
        Assert.Empty(Api.Logs.Named("UnexpectedFailure"));
    }

    [Fact]
    public async Task Business_key_over_the_cap_is_400()
    {
        await DeployAsync(Processes.TwoTasks);
        using var client = Api.ClientAs(TestCaller.Service);
        var body = $$"""{"businessKey":"{{new string('b', EdgeLimits.MaxBusinessKeyLength + 1)}}"}""";

        var response = await client.SendJsonAsync(HttpMethod.Post, Start, body);

        var problem = await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
        Assert.True(problem.Raw.GetProperty("errors").TryGetProperty("businessKey", out _));
        Assert.Equal(0, await InstanceRowsAsync());
    }

    [Fact]
    public async Task History_of_an_ended_instance_and_a_token_beyond_the_end_are_empty_200s()
    {
        await DeployAsync(Processes.StraightThrough);
        using var client = Api.ClientAs(TestCaller.Service);
        var id = await client.StartInstanceAsync(Process);
        var beyond = PageTokens.Encode(new HistoryKey(999, 0));

        var none = await (await client.GetAsync($"/process-instances/{id}/history", Ct)).JsonAsync();
        await Api.DispatchHistoryAsync(Ct);
        var past = await client.GetAsync($"/process-instances/{id}/history?{PageQuery.PageName}={beyond}", Ct);

        Assert.Equal(0, none.GetProperty("items").GetArrayLength());
        Assert.Equal(HttpStatusCode.OK, past.StatusCode);
        Assert.Equal(0, (await past.JsonAsync()).GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task History_of_an_unknown_instance_is_404()
    {
        using var client = Api.ClientAs(TestCaller.Service);

        var response = await client.GetAsync($"/process-instances/{Guid.NewGuid()}/history", Ct);

        await response.AssertProblemAsync(404, ApiErrors.InstanceNotFound);
    }

    [Fact]
    public async Task The_largest_page_size_is_accepted()
    {
        await DeployAsync(Processes.TwoTasks);
        using var client = Api.ClientAs(TestCaller.Service);
        var id = await client.StartInstanceAsync(Process);

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/process-instances/{id}/history?{PageQuery.PageSizeName}=200", Ct)).StatusCode);
    }
}
