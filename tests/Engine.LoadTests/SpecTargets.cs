namespace Engine.LoadTests;

/// <summary>The command mix of the spec (§5.11): the shares of the starts, the completions, the timer and job commands and the rest.</summary>
internal sealed record MixShares(double Start, double Complete, double TimerJob, double Other);

/// <summary>The numbers of spec §5.11–5.12. Nothing else in the tool types them: profiles, verdicts and reports read them here.</summary>
internal static class SpecTargets
{
    public const int CommandsPerSecond = 4000;
    public const int MaxRowsPerStep = 4;
    public const int ActiveInstances = 2_000_000;
    public const int MaxParallelBranches = 10;

    public static readonly TimeSpan CommandP99 = TimeSpan.FromMilliseconds(50);
    public static readonly TimeSpan TimerDriftP99 = TimeSpan.FromSeconds(2);

    public static readonly MixShares Mix = new(Start: 0.25, Complete: 0.50, TimerJob: 0.20, Other: 0.05);
}
