using Engine.LoadTests.Commands;
using Engine.LoadTests.Disk;

namespace Engine.Integration.Tests.Load;

public sealed class DiskBudgetTests
{
    private const long Gb = DiskBudget.BytesPerGb;

    [Fact]
    public void A_plan_inside_the_budget_fits()
    {
        var verdict = DiskBudget.Check(usedBytes: 30 * Gb, plannedBytes: 14 * Gb, budgetBytes: 80 * Gb);

        Assert.True(verdict.Fits);
        Assert.Equal(44 * Gb, verdict.ProjectedBytes);
        Assert.Equal(36 * Gb, verdict.RemainingBytes);
    }

    [Fact]
    public void A_plan_that_reaches_the_budget_exactly_fits_and_one_byte_more_does_not()
    {
        Assert.True(DiskBudget.Check(60 * Gb, 20 * Gb, 80 * Gb).Fits);
        Assert.False(DiskBudget.Check(60 * Gb, (20 * Gb) + 1, 80 * Gb).Fits);
    }

    [Fact]
    public void A_refusal_says_the_numbers_in_gigabytes_and_never_a_connection_string()
    {
        var verdict = DiskBudget.Check(70 * Gb, 15 * Gb, 80 * Gb);

        Assert.False(verdict.Fits);
        Assert.Contains("85", verdict.Message, StringComparison.Ordinal);
        Assert.Contains("80", verdict.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Password", verdict.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(-1, 0, 80)]
    [InlineData(0, -1, 80)]
    [InlineData(0, 0, 0)]
    public void Numbers_that_make_no_sense_are_refused(long used, long planned, long budgetGb)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DiskBudget.Check(used, planned, budgetGb * Gb));
    }

    [Fact]
    public void A_measured_dataset_is_projected_linearly_beyond_its_fixed_part()
    {
        // 20 000 instances took 300 MB over an empty schema of 10 MB; 2 000 000 take 100 times the variable part.
        const long Fixed = 10_000_000;
        const long Measured = 310_000_000;

        var projected = DiskBudget.Project(Measured, Fixed, measuredInstances: 20_000, targetInstances: 2_000_000);

        Assert.Equal(Fixed + (100 * (Measured - Fixed)), projected);
    }

    [Fact]
    public void A_seed_plans_the_large_states_beyond_the_measured_share_and_never_less_than_the_measurement()
    {
        Assert.Equal(1000 * 7000, DiskBudget.SeedBytes(1000, largeShare: 0.10, 7000, measuredLargeShare: 0.10, bytesPerLargeState: 16000));
        Assert.Equal(1000 * 7000, DiskBudget.SeedBytes(1000, largeShare: 0, 7000, measuredLargeShare: 0.10, bytesPerLargeState: 16000));
        Assert.InRange(DiskBudget.SeedBytes(1000, largeShare: 1, 7000, measuredLargeShare: 0.10, bytesPerLargeState: 16000), (1000 * 7000) + (900 * 16000), (1000 * 7000) + (901 * 16000));
        Assert.Throws<ArgumentOutOfRangeException>(() => DiskBudget.SeedBytes(1000, largeShare: 1.5, 7000, 0.10, 16000));
    }

    [Fact]
    public void A_projection_without_a_measurement_is_refused()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DiskBudget.Project(100, 0, measuredInstances: 0, targetInstances: 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => DiskBudget.Project(100, 200, measuredInstances: 10, targetInstances: 10));
    }

    // The sizes of the Task 1 report (GiB): the template 12.6, one clone 12.6, a run grows its database by 17, the log caps at 16,
    // and 0.6 of other files (Task 1 measured a container image there; kept as a small fixed part of what is used).
    private const long Template = 126 * Gb / 10;
    private const long RunGrowth = 17 * Gb;
    private const long WalCap = 16 * Gb;
    private const long Image = 6 * Gb / 10;
    private const long Budget = 80 * Gb;

    [Fact]
    public void The_first_clone_with_its_run_and_the_log_cap_fits()
    {
        // On disk: image, the template, a log of 3 GiB. The step adds one clone; it is the first run database.
        var used = Image + Template + (3 * Gb);

        var planned = DiskBudget.Planned(Template, runDatabasesAfter: 1, RunGrowth, walBytes: 3 * Gb, WalCap);

        Assert.Equal(Template + RunGrowth + (13 * Gb), planned);
        Assert.True(DiskBudget.Check(used, planned, Budget).Fits);
    }

    [Fact]
    public void A_second_clone_is_refused_though_the_disk_holds_far_less_than_the_budget_today()
    {
        // The case of the report: 87 GiB for the template and two 30-minute run databases. On disk now: the image, the template, one
        // clone (not yet run) and a log of 3 GiB, which is 28.8 GiB.
        var used = Image + Template + Template + (3 * Gb);

        var planned = DiskBudget.Planned(Template, runDatabasesAfter: 2, RunGrowth, walBytes: 3 * Gb, WalCap);
        var verdict = DiskBudget.Check(used, planned, Budget);

        Assert.True(used < Budget / 2);
        Assert.False(verdict.Fits);
        Assert.True(verdict.ProjectedBytes > 87 * Gb);
    }

    [Fact]
    public void The_log_headroom_is_what_is_left_of_the_cap_and_never_negative()
    {
        Assert.Equal(13 * Gb, DiskBudget.Planned(0, 0, 0, walBytes: 3 * Gb, WalCap));
        Assert.Equal(0, DiskBudget.Planned(0, 0, 0, walBytes: WalCap + Gb, WalCap));
    }

    [Fact]
    public void A_step_that_fits_the_budget_is_still_refused_when_the_data_drive_has_no_room()
    {
        Assert.True(DiskBudget.CheckFree(freeBytes: 40 * Gb, plannedBytes: 40 * Gb).Fits);
        var verdict = DiskBudget.CheckFree(freeBytes: 20 * Gb, plannedBytes: 30 * Gb);

        Assert.False(verdict.Fits);
        Assert.Equal(-10 * Gb, verdict.RemainingBytes);
        Assert.Throws<ArgumentOutOfRangeException>(() => DiskBudget.CheckFree(-1, 0));
    }

    [Fact]
    public void The_script_passes_the_run_growth_and_the_log_to_the_gate_from_one_named_setting_each()
    {
        var script = LoadFiles.Read("env/load.ps1");

        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(script, @"\$RunGrowthGb\s*=\s*\d+"));
        foreach (var key in new[]
        {
            BudgetCommand.UsedBytes, BudgetCommand.AddedBytes, BudgetCommand.RunDatabasesAfter, BudgetCommand.RunGrowthBytes,
            BudgetCommand.WalBytes, BudgetCommand.WalCapBytes, BudgetCommand.FreeBytes, BudgetCommand.LimitGb,
        })
        {
            Assert.Contains($"--{key}=", script, StringComparison.Ordinal);
        }
    }
}
