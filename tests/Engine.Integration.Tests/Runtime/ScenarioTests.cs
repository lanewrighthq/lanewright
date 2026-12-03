using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Integration.Tests.Infrastructure;
using Engine.Runtime.Jobs;
using Microsoft.Extensions.DependencyInjection;

namespace Engine.Integration.Tests.Runtime;

/// <summary>The bpmn.io processes of Plan 1, run on a real database.</summary>
public class ScenarioTests(PostgresFixture fixture)
{
    private const string Tenant = RuntimeHarness.Tenant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // The harness's one handler serves both service task types (F3).
    private Task<RuntimeHarness> HarnessAsync() => RuntimeHarness.CreateAsync(
        fixture,
        services => services.AddKeyedSingleton<IServiceTaskHandler>(
            "erp.create-po",
            (provider, _) => provider.GetRequiredKeyedService<IServiceTaskHandler>(RuntimeHarness.HandlerType)));

    private static async Task AssertNothingLeftAsync(RuntimeHarness h)
    {
        foreach (var table in new[] { "user_task", "job", "incident", "process_instance" })
        {
            Assert.Equal(0, await h.ScalarAsync<long>($"SELECT count(*) FROM {table}"));
        }
    }

    private async Task<(RuntimeHarness H, Guid Id)> LeaveRequestAsync()
    {
        var h = await HarnessAsync();
        await h.DeployFixtureAsync("bpmnjs-leave-request.bpmn");
        return (h, await h.StartAsync("leave-request", new() { ["manager"] = "ali" }));
    }

    [Fact]
    public async Task Leave_request_approved_path()
    {
        var (h, id) = await LeaveRequestAsync();
        await using var _ = h;
        var task = Assert.Single(await h.TasksAsync(id));
        Assert.Equal(("managerApproval", "ali", "leave-approval"), (task.ElementId, task.Assignee, task.FormKey));
        Assert.Equal(["hr"], task.CandidateGroups);

        await h.CompleteTaskAsync(id, "managerApproval", new() { ["approved"] = true });
        Assert.Equal("send-email", Assert.Single(await h.JobsAsync(id)).HandlerType);
        await h.RunJobsAsync();

        Assert.Equal(InstanceStatus.Completed, (await h.FindAsync(id))!.Status);
        Assert.Equal("notify", Assert.Single(h.Handler.Calls).ElementId);
        await AssertNothingLeftAsync(h);
    }

    [Fact]
    public async Task Leave_request_rejected_path()
    {
        var (h, id) = await LeaveRequestAsync();
        await using var _ = h;

        await h.CompleteTaskAsync(id, "managerApproval", new() { ["approved"] = false });
        await h.RunJobsAsync();

        Assert.Equal(InstanceStatus.Completed, (await h.FindAsync(id))!.Status);
        Assert.Empty(h.Handler.Calls);
        await AssertNothingLeftAsync(h);
    }

    private async Task<(RuntimeHarness H, Guid Id)> BigPurchaseAsync()
    {
        var h = await HarnessAsync();
        await h.DeployFixtureAsync("bpmnjs-purchase-order.bpmn");
        var id = await h.StartAsync("purchase-order", new() { ["amount"] = 20000 });
        await h.CompleteTaskAsync(id, "request");
        return (h, id);
    }

    [Fact]
    public async Task Purchase_big_amount_needs_both_approvals()
    {
        var (h, id) = await BigPurchaseAsync();
        await using var _ = h;
        Assert.Equal(["financeApproval", "managerApproval"], (await h.TasksAsync(id)).Select(task => task.ElementId));
        var timers = await h.JobsAsync(id);
        Assert.Equal(2, timers.Count);
        Assert.All(timers, job => Assert.Equal(("Timer", RuntimeHarness.StartTime.AddDays(2)), (job.Kind, job.DueAt)));

        await h.CompleteTaskAsync(id, "financeApproval");
        await h.CompleteTaskAsync(id, "managerApproval");

        Assert.Equal("erp.create-po", Assert.Single(await h.JobsAsync(id)).HandlerType);
        await h.RunJobsAsync();
        Assert.Equal(InstanceStatus.Completed, (await h.FindAsync(id))!.Status);
        Assert.Equal("createPo", Assert.Single(h.Handler.Calls).ElementId);
        await AssertNothingLeftAsync(h);
    }

    [Fact]
    public async Task Purchase_approval_expires_after_two_days()
    {
        var (h, id) = await BigPurchaseAsync();
        await using var _ = h;
        await h.CompleteTaskAsync(id, "managerApproval");

        await h.AdvanceAsync(TimeSpan.FromDays(2));

        Assert.Equal(InstanceStatus.Terminated, (await h.FindAsync(id))!.Status);
        Assert.Empty(h.Handler.Calls);
        await AssertNothingLeftAsync(h);
    }
}
