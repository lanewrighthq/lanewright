using Engine.Integration.Tests.Infrastructure;
using Xunit.Sdk;

namespace Engine.Integration.Tests.Concurrency;

/// <summary>The checker finds each kind of break it is meant to, so that its silence in the other suites means something.</summary>
public class ConsistencyCheckerTests(PostgresFixture fixture)
{
    // An instance waiting at a task with a boundary timer (a task row and a job row), and an ended one.
    private async Task<(RuntimeHarness H, Guid Active, Guid Ended)> HarnessAsync()
    {
        var h = await RuntimeHarness.CreateAsync(fixture);
        await h.DeployAsync(Processes.BoundaryTask);
        var active = await h.StartAsync();
        await h.DeployAsync(Processes.StraightThrough, "done");
        var ended = await h.StartAsync("done");
        return (h, active, ended);
    }

    private static async Task AssertBrokenAsync(RuntimeHarness h, string sql, string expected)
    {
        await h.ScalarAsync<int>(sql + "; SELECT 1");

        var error = await Assert.ThrowsAsync<FailException>(() => ConsistencyChecker.AssertAsync(h));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_consistent_database_passes()
    {
        var (h, _, _) = await HarnessAsync();
        await using var _ = h;

        await ConsistencyChecker.AssertAsync(h);
    }

    [Fact]
    public async Task A_missing_task_row_is_found()
    {
        var (h, active, _) = await HarnessAsync();
        await using var _ = h;

        await AssertBrokenAsync(h, "DELETE FROM user_task", $"Instance {active} (t1) waits for user_task");
    }

    [Fact]
    public async Task A_missing_boundary_job_is_found()
    {
        var (h, active, _) = await HarnessAsync();
        await using var _ = h;

        await AssertBrokenAsync(h, "DELETE FROM job", $"Instance {active} (t1) waits for job");
    }

    [Fact]
    public async Task A_task_row_the_state_does_not_know_is_found()
    {
        var (h, active, _) = await HarnessAsync();
        await using var _ = h;

        await AssertBrokenAsync(
            h,
            $"INSERT INTO user_task (tenant_id, id, instance_id, element_id, candidate_groups, created_at) VALUES ('t1', gen_random_uuid(), '{active}', 't', '{{}}', '2026-01-01Z')",
            "which its state does not wait for");
    }

    [Fact]
    public async Task A_row_of_an_ended_instance_is_found()
    {
        var (h, _, ended) = await HarnessAsync();
        await using var _ = h;

        await AssertBrokenAsync(
            h,
            $"INSERT INTO incident (tenant_id, id, instance_id, element_id, code, message, created_at) VALUES ('t1', gen_random_uuid(), '{ended}', 'e', 'c', 'm', '2026-01-01Z')",
            $"belongs to instance {ended}, which is not active");
    }

    [Fact]
    public async Task An_instance_both_active_and_ended_is_found()
    {
        var (h, active, _) = await HarnessAsync();
        await using var _ = h;

        await AssertBrokenAsync(
            h,
            $"INSERT INTO instance_summary (tenant_id, id, definition_id, status, started_at, ended_at) SELECT tenant_id, id, definition_id, 'Completed', started_at, started_at FROM process_instance WHERE id = '{active}'",
            "is both in process_instance and in instance_summary");
    }

    [Fact]
    public async Task A_gap_in_the_history_is_found()
    {
        var (h, active, _) = await HarnessAsync();
        await using var _ = h;
        await h.DispatchAsync();

        await AssertBrokenAsync(
            h, $"DELETE FROM history_event WHERE instance_id = '{active}' AND ordinal = 2", "the ordinals of version 1 have a gap");
    }

    [Fact]
    public async Task A_history_event_written_twice_is_found()
    {
        var (h, _, ended) = await HarnessAsync();
        await using var _ = h;
        await h.DispatchAsync();

        await AssertBrokenAsync(
            h,
            $"INSERT INTO history_event SELECT * FROM history_event WHERE instance_id = '{ended}' AND ordinal = 0",
            "has a history event written twice");
    }

    [Fact]
    public async Task A_history_behind_the_version_is_found()
    {
        var (h, active, _) = await HarnessAsync();
        await using var _ = h;

        await AssertBrokenAsync(h, $"UPDATE process_instance SET version = 2 WHERE id = '{active}'", "is at version 2, its history ends at 1");
    }

    [Fact]
    public async Task A_row_set_aside_in_the_outbox_is_found()
    {
        var (h, _, _) = await HarnessAsync();
        await using var _ = h;

        await AssertBrokenAsync(
            h,
            "INSERT INTO outbox (tenant_id, kind, payload, created_at) VALUES ('t1', 'history_failed', '[]', '2026-01-01Z')",
            "row(s) of kind 'history_failed'");
    }
}
