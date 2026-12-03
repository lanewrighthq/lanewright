using Engine.Core.Execution;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Hosting;

namespace Engine.LoadTests.Results;

/// <summary>The verdicts against the spec (§5.12). A number that was not measured has not passed.</summary>
internal static class Verdicts
{
    public const string ClientCommandP99 = "command-p99-client";
    public const string EngineCommandP99 = "command-p99-engine";
    public const string TimerDriftP99 = "timer-drift-p99";
    public const string RowsPerCommand = "rows-per-command";
    public const string Rate = "rate";
    public const string Failures = "failures";

    private const string Milliseconds = "ms";
    private const string Seconds = "s";
    private const string RowsUnit = "rows";
    private const string CommandsPerSecond = "commands/s";
    private const string Calls = "calls";

    /// <summary>The note that goes under the verdict table in every report: what each verdict covers.</summary>
    public const string ScopeNote =
        "The client p99 is judged on the single-command actions (start, complete-assigned, set-variables, cancel: about 75 % of the commands); "
        + "complete-group is a claim and a completion, two requests, and is reported, not judged. The engine p99 covers every command, "
        + "the workers' 20 % included. rows-per-command is the mean over all commands, not the limit of one step. "
        + "A verdict whose p99 rests on fewer samples than the profile's MinVerdictSamples is reported as insufficient and has not passed.";

    /// <summary>
    /// The verdicts of one result. Both views of the command latency must pass (K106): the client's (which sees the whole call, from the
    /// due time) and the engine's (the only view of the twenty percent that workers send). The mean of the rows written per command is
    /// reported here; the limit of one step is a test of its own (J5).
    /// </summary>
    public static IReadOnlyList<Verdict> Spec(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var commandLimit = SpecTargets.CommandP99.TotalMilliseconds;
        var minimum = result.Settings.MinVerdictSamples;
        var commands = result.Client.Where(action => action.Class == ActionClass.Command && action.Sent > 0).ToList();
        var clientP99 = commands.Where(action => action.Sent >= minimum).Select(action => action.P99.TotalMilliseconds).ToList();
        var engineP99 = HostNumbers.CommandP99Measured(result.Hosts, minimum);
        var delay = HostNumbers.JobDelayP99Measured(result.Hosts, minimum, InstrumentNames.TimerKind);
        var fire = HostNumbers.CommandP99Measured(result.Hosts, minimum, nameof(FireTimer));
        var drift = delay.Value is { } late && fire.Value is { } fired ? late + fired : (double?)null;
        var applied = HostNumbers.Applied(result.Hosts);
        var window = result.Window.TotalSeconds;
        return
        [
            clientP99.Count == 0 && commands.Count > 0
                ? Verdict.NotEnoughSamples(ClientCommandP99, commandLimit, Milliseconds)
                : Verdict.AtMost(ClientCommandP99, clientP99.Count == 0 ? null : clientP99.Max(), commandLimit, Milliseconds),
            engineP99.Insufficient
                ? Verdict.NotEnoughSamples(EngineCommandP99, commandLimit, Milliseconds)
                : Verdict.AtMost(EngineCommandP99, engineP99.Value is { } engine ? engine * 1000 : null, commandLimit, Milliseconds),
            (delay.Insufficient || fire.Insufficient) && drift is null
                ? Verdict.NotEnoughSamples(TimerDriftP99, SpecTargets.TimerDriftP99.TotalSeconds, Seconds)
                : Verdict.AtMost(TimerDriftP99, drift, SpecTargets.TimerDriftP99.TotalSeconds, Seconds),
            Verdict.AtMost(RowsPerCommand, result.Database.RowsWrittenPerCommand, SpecTargets.MaxRowsPerStep, RowsUnit),
            Verdict.AtLeast(Rate, window > 0 && applied > 0 ? applied / window : null, result.IntendedRate * RunRules.RateFloor, CommandsPerSecond),
            Verdict.AtMost(Failures, result.Client.Sum(action => action.Failed), 0, Calls),
        ];
    }
}
