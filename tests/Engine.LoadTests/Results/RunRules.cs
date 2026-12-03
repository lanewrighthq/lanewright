namespace Engine.LoadTests.Results;

/// <summary>The numbers that decide whether a run, or the dataset it starts from, is valid, and what counts as a change (the tool's own limits, once).</summary>
internal static class RunRules
{
    /// <summary>How far the planner row estimate of a large dataset may be from the seeded count (J20): an estimate is a statistic.</summary>
    public const double EstimateTolerance = 0.01;

    /// <summary>How far the measured share of a class of commands may be from the spec's, absolute (2 percentage points).</summary>
    public const double MixTolerance = 0.02;

    /// <summary>How far the number of active instances may move during a run, as a share of the start: more means the workload is not stationary.</summary>
    public const double PopulationDrift = 0.10;

    /// <summary>The smallest difference a comparison may call a change; a smaller one is noise.</summary>
    public const double MinEffect = 0.05;

    /// <summary>How many statements a result keeps, the most expensive first.</summary>
    public const int StatementCount = 40;

    /// <summary>
    /// The share of an action's calls the API may refuse because the task was claimed or gone. The feed gives each task to one user once, so
    /// the honest number is zero; more means a task was handed out twice, or the workload races with itself.
    /// </summary>
    public const double RefusedShareLimit = 0.001;

    /// <summary>The share of the intended rate the nodes must have applied for the run to count as having kept it.</summary>
    public const double RateFloor = 0.99;
}
