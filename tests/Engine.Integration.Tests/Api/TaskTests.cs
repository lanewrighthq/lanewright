using System.Net;
using System.Text.Json;
using Engine.Api.Problems;
using Engine.Api;
using Engine.Api.Contracts;
using Engine.Api.Http;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.History;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Api;

public class TaskTests(PostgresFixture fixture) : ApiTest(fixture)
{
    // A task that is assigned to ${initiator} (candidates hr, it), one that no one is assigned to (candidates hr), and
    // a process with two tasks in a row.
    private const string Assigned = "p";
    private const string Unassigned = "g";
    private const string InARow = "two";

    public static TheoryData<string> NotExactlyOneFilter => new()
    {
        string.Empty,
        $"?{TaskFilter.AssigneeName}=alice&{TaskFilter.CandidateGroupName}=hr",
        $"?{TaskFilter.AssigneeName}=",
        $"?{TaskFilter.CandidateGroupName}=%20",
    };

    public static TheoryData<string> UnusableFilters => new()
    {
        $"?{TaskFilter.AssigneeName}={new string('a', EdgeLimits.MaxNameLength + 1)}",
        $"?{TaskFilter.AssigneeName}=a%00",
        $"?{TaskFilter.CandidateGroupName}={new string('g', EdgeLimits.MaxNameLength + 1)}",
        $"?{TaskFilter.CandidateGroupName}=g%00",
    };

    public static TheoryData<string> BadPaging => new()
    {
        $"&{PageQuery.PageSizeName}=0",
        $"&{PageQuery.PageSizeName}=-2",
        $"&{PageQuery.PageSizeName}={new ApiOptions().MaxPageSize + 1}",
        $"&{PageQuery.PageSizeName}=abc",
        $"&{PageQuery.PageName}=!!",
        $"&{PageQuery.PageName}=e30",
    };

    private async Task DeployAllAsync()
    {
        foreach (var (body, id) in new[] { (Processes.UserTask, Assigned), (Processes.GroupTask, Unassigned), (Processes.TwoTasks, InARow) })
        {
            await DeployAsync(body, id);
        }
    }

    // Starts the process and returns the instance and its (first) task.
    private async Task<(Guid InstanceId, Guid TaskId)> StartAsync(string process, string? initiator = null)
    {
        using var service = Api.ClientAs(TestCaller.Service);
        var json = initiator is null ? "{}" : $$$"""{"variables":{"initiator":"{{{initiator}}}"}}""";
        var instanceId = await service.StartInstanceAsync(process, json);
        var taskId = await ScalarAsync<Guid>(
            "SELECT id FROM user_task WHERE instance_id = @instanceId ORDER BY element_id LIMIT 1", new { instanceId });
        return (instanceId, taskId);
    }

    private static Task<HttpResponseMessage> ClaimAsync(HttpClient client, Guid taskId) =>
        client.PostAsync($"/tasks/{taskId}/claim", content: null, Ct);

    private static Task<HttpResponseMessage> CompleteAsync(
        HttpClient client, Guid taskId, string? json = "{}", string? key = null) =>
        client.SendJsonAsync(HttpMethod.Post, $"/tasks/{taskId}/complete", json, key);

    private Task<long> OpenTasksAsync() => ScalarAsync<long>("SELECT count(*) FROM user_task");

    private static async Task<List<JsonElement>> ItemsAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync($"/tasks{query}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return [.. (await response.JsonAsync()).GetProperty("items").EnumerateArray()];
    }

    // Who the history says completed the instance's task, once the history is dispatched.
    private async Task<string?> CompletedByAsync(Guid instanceId)
    {
        await Api.DispatchHistoryAsync(Ct);
        var history = await Api.Services.GetRequiredService<HistoryStore>().ReadAsync(RuntimeHarness.Tenant, instanceId, Ct);
        var completed = Assert.Single(history, entry => entry.Kind == "UserTaskCompleted");
        using var data = JsonDocument.Parse(completed.DataJson!);
        return data.RootElement.GetProperty("completedBy").GetString();
    }

    // A trigger that logs every UPDATE of a task: the engine only ever deletes one, so an UPDATE is a claim.
    private async Task LogTaskUpdatesAsync()
    {
        await using var command = Db.CreateCommand(
            """
            CREATE TABLE task_update_log (task_id uuid NOT NULL);
            CREATE FUNCTION log_task_update() RETURNS trigger LANGUAGE plpgsql AS $body$
            BEGIN INSERT INTO task_update_log VALUES (NEW.id); RETURN NEW; END
            $body$;
            CREATE TRIGGER task_update_log AFTER UPDATE ON user_task FOR EACH ROW EXECUTE FUNCTION log_task_update();
            """);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private Task<long> TaskUpdatesAsync() => ScalarAsync<long>("SELECT count(*) FROM task_update_log");

    [Fact]
    public async Task User_lists_own_tasks_and_group_tasks()
    {
        await DeployAllAsync();
        var (instanceId, aliceTask) = await StartAsync(Assigned, "alice");
        var (_, bobTask) = await StartAsync(Assigned, "bob");
        var (_, groupTask) = await StartAsync(Unassigned);
        using var alice = Api.ClientAs(TestCaller.Alice);

        var own = await ItemsAsync(alice, $"?{TaskFilter.AssigneeName}=alice");
        var hr = await ItemsAsync(alice, $"?{TaskFilter.CandidateGroupName}=hr");

        var task = Assert.Single(own);
        Assert.Equal(aliceTask, task.GetProperty("id").GetGuid());
        Assert.Equal(instanceId, task.GetProperty("instanceId").GetGuid());
        Assert.Equal("t", task.GetProperty("elementId").GetString());
        Assert.Equal("alice", task.GetProperty("assignee").GetString());
        Assert.Equal(["hr", "it"], task.GetProperty("candidateGroups").EnumerateArray().Select(group => group.GetString()).Order());
        Assert.Equal("leave-form", task.GetProperty("formKey").GetString());
        Assert.Equal(JsonValueKind.Null, task.GetProperty("dueAt").ValueKind);
        Assert.True(task.GetProperty("createdAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddMinutes(-5));
        Assert.Equal(
            new[] { aliceTask, bobTask, groupTask }.Order(), hr.Select(item => item.GetProperty("id").GetGuid()).Order());
        Assert.Contains(hr, item => item.GetProperty("assignee").ValueKind == JsonValueKind.Null);
    }

    [Fact]
    public async Task A_due_time_is_listed()
    {
        await DeployAllAsync();
        var (_, taskId) = await StartAsync(Assigned, "alice");
        var due = new DateTimeOffset(2027, 1, 2, 3, 4, 5, TimeSpan.Zero);
        await TaskRows.SetDueAsync(Db, taskId, due, Ct);
        using var alice = Api.ClientAs(TestCaller.Alice);

        var task = Assert.Single(await ItemsAsync(alice, $"?{TaskFilter.AssigneeName}=alice"));

        Assert.Equal(due, task.GetProperty("dueAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Listing_pages_by_creation_to_the_end()
    {
        await DeployAllAsync();
        for (var i = 0; i < 5; i++)
        {
            await StartAsync(Assigned, "alice");
        }

        var expected = await QueryAsync<Guid>("SELECT id FROM user_task ORDER BY created_at, id");
        using var alice = Api.ClientAs(TestCaller.Alice);
        var ids = new List<Guid>();
        var sizes = new List<int>();
        var path = $"/tasks?{TaskFilter.AssigneeName}=alice&{PageQuery.PageSizeName}=2";
        string? next;
        do
        {
            var page = await (await alice.GetAsync(path, Ct)).JsonAsync();
            var items = page.GetProperty("items").EnumerateArray().ToList();
            ids.AddRange(items.Select(item => item.GetProperty("id").GetGuid()));
            sizes.Add(items.Count);
            next = page.GetProperty("nextPage").GetString();
            path = $"/tasks?{TaskFilter.AssigneeName}=alice&{PageQuery.PageSizeName}=2&{PageQuery.PageName}={Uri.EscapeDataString(next ?? string.Empty)}";
        }
        while (next is not null && sizes.Count < 20);

        Assert.Equal([2, 2, 1], sizes);
        Assert.Equal(expected, ids);
    }

    [Fact]
    public async Task Group_listing_is_filtered_by_tenant()
    {
        await DeployAllAsync();
        await StartAsync(Unassigned);
        using var foreign = Api.ClientAs(TestCaller.AliceInOtherTenant);

        Assert.Empty(await ItemsAsync(foreign, $"?{TaskFilter.CandidateGroupName}=hr"));
        Assert.Empty(await ItemsAsync(foreign, $"?{TaskFilter.AssigneeName}=alice"));
    }

    [Theory]
    [MemberData(nameof(NotExactlyOneFilter), DisableDiscoveryEnumeration = true)]
    public async Task Listing_needs_exactly_one_filter(string query)
    {
        using var alice = Api.ClientAs(TestCaller.Alice);

        var response = await alice.GetAsync($"/tasks{query}", Ct);

        await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
    }

    [Theory]
    [MemberData(nameof(UnusableFilters), DisableDiscoveryEnumeration = true)]
    public async Task Unusable_filter_is_400(string query)
    {
        using var admin = Api.ClientAs(TestCaller.Admin);

        var response = await admin.GetAsync($"/tasks{query}", Ct);

        await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
    }

    [Theory]
    [InlineData(TaskFilter.AssigneeName)]
    [InlineData(TaskFilter.CandidateGroupName)]
    public async Task Overlong_filter_is_400_under_its_camelCase_key(string name)
    {
        using var admin = Api.ClientAs(TestCaller.Admin);

        var response = await admin.GetAsync($"/tasks?{name}={new string('x', EdgeLimits.MaxNameLength + 1)}", Ct);

        var problem = await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
        Assert.True(problem.Raw.GetProperty("errors").TryGetProperty(name, out _), problem.Raw.GetRawText());
    }

    [Theory]
    [MemberData(nameof(BadPaging), DisableDiscoveryEnumeration = true)]
    public async Task Bad_paging_is_400(string paging)
    {
        using var alice = Api.ClientAs(TestCaller.Alice);

        var response = await alice.GetAsync($"/tasks?{TaskFilter.AssigneeName}=alice{paging}", Ct);

        await response.AssertProblemAsync(400, ApiErrors.InvalidRequest);
    }

    [Theory]
    [InlineData($"?{TaskFilter.AssigneeName}=bob")]
    [InlineData($"?{TaskFilter.CandidateGroupName}=finance")]
    public async Task User_cannot_list_others_tasks_or_foreign_groups(string query)
    {
        await DeployAllAsync();
        await StartAsync(Assigned, "bob");
        using var alice = Api.ClientAs(TestCaller.Alice);
        using var admin = Api.ClientAs(TestCaller.Admin);

        await (await alice.GetAsync($"/tasks{query}", Ct)).AssertProblemAsync(403, ApiErrors.Forbidden);

        Assert.Equal(HttpStatusCode.OK, (await admin.GetAsync($"/tasks{query}", Ct)).StatusCode);
    }

    [Fact]
    public async Task Listing_needs_a_token()
    {
        using var anonymous = Api.ClientAs(null);

        await (await anonymous.GetAsync($"/tasks?{TaskFilter.AssigneeName}=alice", Ct)).AssertProblemAsync(401, ApiErrors.Unauthenticated);
    }

    [Fact]
    public async Task Claim_rules()
    {
        await DeployAllAsync();
        var (_, first) = await StartAsync(Unassigned);
        var (_, second) = await StartAsync(Unassigned);
        using var alice = Api.ClientAs(TestCaller.Alice);
        using var bob = Api.ClientAs(TestCaller.Bob);
        using var carol = Api.ClientAs(TestCaller.Carol);

        var claimed = await ClaimAsync(alice, first);
        var other = await ClaimAsync(bob, first);
        var outsider = await ClaimAsync(carol, second);
        var unknown = await ClaimAsync(alice, Guid.NewGuid());

        Assert.Equal(HttpStatusCode.OK, claimed.StatusCode);
        var task = await claimed.JsonAsync();
        Assert.Equal((first, "alice", "review-form"), (task.GetProperty("id").GetGuid(), task.GetProperty("assignee").GetString(), task.GetProperty("formKey").GetString()));
        await other.AssertProblemAsync(409, ApiErrors.TaskClaimed);
        await outsider.AssertProblemAsync(403, ApiErrors.Forbidden);
        await unknown.AssertProblemAsync(404, ApiErrors.TaskNotFound);
        Assert.Equal("alice", await TaskRows.AssigneeAsync(Db, first, Ct));
        Assert.Null(await TaskRows.AssigneeAsync(Db, second, Ct));
    }

    [Fact]
    public async Task Claiming_again_as_the_holder_is_200_and_an_admin_claims_whatever_the_groups()
    {
        await DeployAllAsync();
        var (_, first) = await StartAsync(Unassigned);
        var (_, second) = await StartAsync(Unassigned);
        using var alice = Api.ClientAs(TestCaller.Alice);
        using var admin = Api.ClientAs(TestCaller.Admin);
        using var carol = Api.ClientAs(TestCaller.Carol);

        Assert.Equal(HttpStatusCode.OK, (await ClaimAsync(alice, first)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ClaimAsync(alice, first)).StatusCode);
        var adminClaim = await ClaimAsync(admin, second);

        Assert.Equal(HttpStatusCode.OK, adminClaim.StatusCode);
        Assert.Equal("admin-1", (await adminClaim.JsonAsync()).GetProperty("assignee").GetString());
        await (await ClaimAsync(carol, second)).AssertProblemAsync(409, ApiErrors.TaskClaimed);
    }

    [Fact]
    public async Task Claim_of_another_tenants_task_is_404()
    {
        await DeployAllAsync();
        var (_, taskId) = await StartAsync(Unassigned);
        using var foreign = Api.ClientAs(TestCaller.AliceInOtherTenant);

        await (await ClaimAsync(foreign, taskId)).AssertProblemAsync(404, ApiErrors.TaskNotFound);
        Assert.Null(await TaskRows.AssigneeAsync(Db, taskId, Ct));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData(null)]
    public async Task Completing_an_unassigned_task_claims_it(string? body)
    {
        await DeployAllAsync();
        var (instanceId, taskId) = await StartAsync(Unassigned);
        using var bob = Api.ClientAs(TestCaller.Bob);

        var response = await CompleteAsync(bob, taskId, body);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(instanceId, (await response.JsonAsync()).GetProperty("instanceId").GetGuid());
        Assert.Equal("bob", await CompletedByAsync(instanceId));
        Assert.Equal(0, await OpenTasksAsync());
    }

    [Fact]
    public async Task User_outside_the_groups_cannot_complete_an_unassigned_task()
    {
        await DeployAllAsync();
        var (_, taskId) = await StartAsync(Unassigned);
        using var carol = Api.ClientAs(TestCaller.Carol);

        await (await CompleteAsync(carol, taskId)).AssertProblemAsync(403, ApiErrors.Forbidden);

        Assert.Equal(1, await OpenTasksAsync());
        Assert.Null(await TaskRows.AssigneeAsync(Db, taskId, Ct));
    }

    [Fact]
    public async Task Task_claimed_by_another_is_409_for_users_and_completable_by_an_admin()
    {
        await DeployAllAsync();
        var (instanceId, taskId) = await StartAsync(Unassigned);
        using var alice = Api.ClientAs(TestCaller.Alice);
        using var bob = Api.ClientAs(TestCaller.Bob);
        using var admin = Api.ClientAs(TestCaller.Admin);
        await ClaimAsync(alice, taskId);

        await (await CompleteAsync(bob, taskId)).AssertProblemAsync(409, ApiErrors.TaskClaimed);
        Assert.Equal(1, await OpenTasksAsync());
        var response = await CompleteAsync(admin, taskId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("admin-1", await CompletedByAsync(instanceId));
    }

    [Fact]
    public async Task A_task_assigned_by_the_process_is_completed_by_its_assignee_only()
    {
        await DeployAllAsync();
        var (_, taskId) = await StartAsync(Assigned, "alice");
        using var bob = Api.ClientAs(TestCaller.Bob);
        using var alice = Api.ClientAs(TestCaller.Alice);

        await (await CompleteAsync(bob, taskId)).AssertProblemAsync(409, ApiErrors.TaskClaimed);
        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(alice, taskId)).StatusCode);
        Assert.Equal(0, await OpenTasksAsync());
    }

    [Fact]
    public async Task Completing_ones_own_task_writes_no_row_of_the_task()
    {
        // What this proves: no UPDATE of the task row happens for the assignee's own completion. It cannot tell a
        // skipped claim from a claim that matches no row (the guard writes nothing for both); the path itself is
        // Classify's, and A_claim_by_the_assignee_writes_nothing covers the store.
        await DeployAllAsync();
        await LogTaskUpdatesAsync();
        var (_, own) = await StartAsync(Assigned, "alice");
        var (_, group) = await StartAsync(Unassigned);
        using var alice = Api.ClientAs(TestCaller.Alice);
        using var bob = Api.ClientAs(TestCaller.Bob);

        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(alice, own)).StatusCode);
        Assert.Equal(0, await TaskUpdatesAsync());

        // The log works: completing an unassigned task claims it, which is one UPDATE.
        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(bob, group)).StatusCode);
        Assert.Equal(1, await TaskUpdatesAsync());
    }

    [Fact]
    public async Task Retried_keyed_completion_replays_instead_of_404()
    {
        await DeployAllAsync();
        var (instanceId, taskId) = await StartAsync(Assigned, "alice");
        using var alice = Api.ClientAs(TestCaller.Alice);

        var first = await CompleteAsync(alice, taskId, "{}", "k");
        var second = await CompleteAsync(alice, taskId, "{}", "k");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.False(first.Headers.Contains(IdempotencyKey.ReplayedHeader));
        Assert.Equal("true", Assert.Single(second.Headers.GetValues(IdempotencyKey.ReplayedHeader)));
        Assert.Equal(instanceId, (await first.JsonAsync()).GetProperty("instanceId").GetGuid());
        Assert.Equal(instanceId, (await second.JsonAsync()).GetProperty("instanceId").GetGuid());
    }

    [Fact]
    public async Task Completing_an_unknown_task_is_404()
    {
        using var bob = Api.ClientAs(TestCaller.Bob);
        using var admin = Api.ClientAs(TestCaller.Admin);

        await (await CompleteAsync(bob, Guid.NewGuid())).AssertProblemAsync(404, ApiErrors.TaskNotFound);
        await (await CompleteAsync(admin, Guid.NewGuid())).AssertProblemAsync(404, ApiErrors.TaskNotFound);
    }

    [Fact]
    public async Task Completion_variables_reach_the_instance()
    {
        await DeployAllAsync();
        var (instanceId, taskId) = await StartAsync(InARow);
        using var admin = Api.ClientAs(TestCaller.Admin);

        var response = await CompleteAsync(admin, taskId, """{"variables":{"approved":true}}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var instance = await (await admin.GetAsync($"/process-instances/{instanceId}", Ct)).JsonAsync();
        Assert.True(instance.GetProperty("variables").GetProperty("approved").GetBoolean());
    }

    [Theory]
    [InlineData("""{"variables":[1]}""")]
    [InlineData("""{"variables":"text"}""")]
    public async Task Variables_that_are_not_an_object_are_400_and_claim_nothing(string body)
    {
        await DeployAllAsync();
        var (_, taskId) = await StartAsync(Unassigned);
        using var bob = Api.ClientAs(TestCaller.Bob);

        await (await CompleteAsync(bob, taskId, body)).AssertProblemAsync(400, ApiErrors.InvalidRequest);

        Assert.Null(await TaskRows.AssigneeAsync(Db, taskId, Ct));
    }

    [Fact]
    public async Task Refused_completion_keeps_the_claim()
    {
        await DeployAllAsync();
        var (_, taskId) = await StartAsync(Unassigned);
        using var bob = Api.ClientAs(TestCaller.Bob);

        var response = await CompleteAsync(bob, taskId, """{"variables":{"s":"\u0000"}}""");

        await response.AssertProblemAsync(400, ApiErrors.InvalidVariables);
        Assert.Equal("bob", await TaskRows.AssigneeAsync(Db, taskId, Ct));
        Assert.Equal(1, await OpenTasksAsync());

        // The same user retries with a body the engine accepts: the task is theirs, so it completes.
        Assert.Equal(HttpStatusCode.OK, (await CompleteAsync(bob, taskId, """{"variables":{"s":"ok"}}""")).StatusCode);
        Assert.Equal(0, await OpenTasksAsync());
    }

    [Fact]
    public async Task Task_routes_need_a_token_and_a_guid()
    {
        using var anonymous = Api.ClientAs(null);
        using var bob = Api.ClientAs(TestCaller.Bob);

        await (await ClaimAsync(anonymous, Guid.NewGuid())).AssertProblemAsync(401, ApiErrors.Unauthenticated);
        await (await CompleteAsync(anonymous, Guid.NewGuid())).AssertProblemAsync(401, ApiErrors.Unauthenticated);
        await (await bob.PostAsync("/tasks/not-a-guid/claim", content: null, Ct)).AssertProblemAsync(404, ApiErrors.NotFound);
    }
}
