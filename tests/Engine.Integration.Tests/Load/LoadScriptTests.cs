using Engine.LoadTests.Commands;
using Engine.LoadTests.Profiles;

namespace Engine.Integration.Tests.Load;

/// <summary>What the verbs of <c>env/load.ps1</c> hand the tool: the script runs in PowerShell, the server and the tool are replaced.</summary>
public sealed class LoadScriptTests
{
    private const string BudgetPrefix = "--Budget:";

    [Fact]
    public async Task A_seed_override_reaches_the_disk_gate_and_the_seed_alike_and_a_variant_has_its_own_template()
    {
        Assert.SkipWhen(LoadScript.PowerShell is null, LoadScript.NoPowerShell);

        var run = await LoadScript.RunVerbAsync("seed", LoadProfile.Ci, "large", "--Load:LargeShare=1");

        Assert.True(run.ExitCode == 0, run.Error);
        var calls = run.ToolCalls;
        Assert.Equal(2, calls.Count);
        var (gate, seed) = (calls[0], calls[1]);
        Assert.Equal(["budget", "seed"], gate.Arguments[..2]);
        Assert.Equal("engine_load_seed_ci_large", seed.Database);
        Assert.Equal("seed", seed.Arguments[0]);
        Assert.Contains("--Load:LargeShare=1", seed.Arguments);

        // The gate plans with the seed's own arguments, so it plans what the seed makes.
        var gateSeedArguments = gate.Arguments[2..].Where(argument => !argument.StartsWith(BudgetPrefix, StringComparison.Ordinal)).ToArray();
        Assert.Equal(seed.Arguments[1..], gateSeedArguments);
        var planArguments = gate.Arguments[2..];
        var plan = BudgetCommand.SeedBytes(ToolSettings.From(planArguments), planArguments);
        var withoutOverride = planArguments.Where(argument => argument != "--Load:LargeShare=1").ToArray();
        Assert.True(plan > BudgetCommand.SeedBytes(ToolSettings.From(withoutOverride), withoutOverride), "The large-state share is not in the plan.");
    }

    [Fact]
    public async Task A_seed_of_another_size_is_planned_at_that_size()
    {
        Assert.SkipWhen(LoadScript.PowerShell is null, LoadScript.NoPowerShell);

        var run = await LoadScript.RunVerbAsync("seed", LoadProfile.Ci, "--Load:ActiveInstances=2000000");

        Assert.True(run.ExitCode == 0, run.Error);
        var planArguments = run.ToolCalls[0].Arguments[2..];
        var settings = ToolSettings.From(planArguments);
        Assert.Equal(2_000_000 * settings.RequiredNumber(BudgetCommand.BytesPerInstance), BudgetCommand.SeedBytes(settings, planArguments));
        Assert.Equal("engine_load_seed_ci", run.ToolCalls[1].Database);
    }

    [Fact]
    public async Task A_seed_that_names_its_profile_with_a_setting_is_refused_before_the_tool_runs()
    {
        Assert.SkipWhen(LoadScript.PowerShell is null, LoadScript.NoPowerShell);

        var run = await LoadScript.RunVerbAsync("seed", LoadProfile.Ci, "--Load:Name=full");

        Assert.NotEqual(0, run.ExitCode);
        Assert.Empty(run.ToolCalls);
        Assert.Contains("--Load:Name", run.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("seed", new[] { LoadProfile.Ci })]
    [InlineData("host", new[] { "api", "engine_load_run_ci1" })]
    [InlineData("run", new[] { "baseline", "engine_load_run_ci1" })]
    public async Task A_verb_without_settings_hands_the_tool_no_empty_argument(string verb, string[] arguments)
    {
        Assert.SkipWhen(LoadScript.PowerShell is null, LoadScript.NoPowerShell);

        var run = await LoadScript.RunVerbAsync(verb, arguments);

        Assert.True(run.ExitCode == 0, run.Error);
        Assert.NotEmpty(run.ToolCalls);
        Assert.All(run.ToolCalls, call => Assert.DoesNotContain(call.Arguments, argument => string.IsNullOrEmpty(argument)));
    }

    [Theory]
    [InlineData("host", new[] { "api", "engine_load_run_ci1", "--Load:Handler:Mode=Slow", "--Load:Handler:Delay=00:00:01" })]
    [InlineData("run", new[] { "baseline", "engine_load_run_ci1", "--Load:Handler:Mode=Slow", "--Load:Handler:Delay=00:00:01" })]
    public async Task Host_and_run_hand_their_settings_to_the_tool_in_one_piece_and_last(string verb, string[] arguments)
    {
        Assert.SkipWhen(LoadScript.PowerShell is null, LoadScript.NoPowerShell);

        var run = await LoadScript.RunVerbAsync(verb, arguments);

        Assert.True(run.ExitCode == 0, run.Error);
        var call = Assert.Single(run.ToolCalls);
        Assert.Equal("engine_load_run_ci1", call.Database);

        // Last, so that they replace what the script sets.
        Assert.Equal(arguments[2..], call.Arguments[^2..]);
    }
}
