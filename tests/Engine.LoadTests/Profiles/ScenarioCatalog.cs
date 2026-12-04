using Engine.LoadTests.Hosting;
using Engine.LoadTests.Populations;
using Engine.Runtime.Jobs;

namespace Engine.LoadTests.Profiles;

/// <summary>
/// One scenario: what it changes in the profile, what the operator changes in the host, and whether the command mix of the spec
/// applies to it. A scenario that changes the processes or the mix is exempt from the mix check (J7); every other validity rule holds.
/// </summary>
/// <param name="Answers">The question it answers and where it comes from.</param>
/// <param name="HostArguments">Arguments the nodes must be started with; empty when the profile alone makes the scenario.</param>
/// <param name="Operator">What the operator does during the window; empty when nothing.</param>
/// <param name="Runner">Whether <c>run</c> can drive it with the open-loop workload.</param>
internal sealed record ScenarioInfo(
    string Name, bool MixCheck, string Answers, IReadOnlyList<string> HostArguments, string Operator, bool Runner, Func<LoadProfile, LoadProfile> Apply);

/// <summary>The scenario catalog (name to overrides). The names are the first argument of <c>run</c>.</summary>
internal static class ScenarioCatalog
{
    public const string Baseline = "baseline";
    public const string Ramp = "ramp";
    public const string Keyed = "keyed";
    public const string Contention = "contention";
    public const string Reads = "reads";
    public const string LargeState = "large-state";
    public const string SlowHandler = "slow-handler";
    public const string Fairness = "fairness";
    public const string Outage = "outage";
    public const string Telemetry = "telemetry";
    public const string Deploy = "deploy";

    // The steps of the ramp, as factors of the profile's rate.
    private static readonly double[] RampSteps = [0.25, 0.5, 0.75, 1.0, 1.25];

    // How much more the read scenario reads than the profile.
    private const int ReadMultiplier = 10;
    private const double HalfOfTheReads = 0.5;

    // The slow handler outlasts the executor's handler timeout, so that it is abandoned (J7); the fairness handler is slow but not that slow.
    private static readonly TimeSpan HandlerTimeout = new JobExecutorOptions().HandlerTimeout;
    private static readonly TimeSpan AbandonedHandlerDelay = HandlerTimeout + TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SlowHandlerDelay = TimeSpan.FromSeconds(1);
    private const double HalfOfTheStarts = 0.5;
    private const double SampledTraces = 0.1;

    private static readonly IReadOnlyList<ScenarioInfo> All =
    [
        new(Baseline, true, "Does the engine hold the spec's rate and p99 (spec 5.12)?", [], string.Empty, true, profile => profile),
        new(
            Ramp, true, "Where is the knee, and what happens past it (Plan 3 #6)?", [], string.Empty, true,
            profile => profile.With(p => p.RateSteps = RampSteps)),
        new(
            Keyed, true, "What do idempotency keys cost, and how fast does the key table grow (Plan 2 #4)?", [], string.Empty, true,
            profile => profile.With(p => p.IdempotencyKeys = true)),
        new(
            Contention, false, "How often do ten parallel branches conflict, and are runs wasted (Plan 2 #7)?", [], string.Empty, true,
            profile => profile.With(p => p.ParallelStartsOnly = true)),
        new(
            Reads, true, "What do many lists and reads of ended instances cost (K78, M2, Plan 2 #8)?", [], string.Empty, true,
            profile => profile.With(p =>
            {
                p.AssigneeListsPerSecond *= ReadMultiplier;
                p.GroupListsPerSecond *= ReadMultiplier;
                p.InstanceReadsPerSecond *= ReadMultiplier;
                p.EndedInstanceReadShare = HalfOfTheReads;
            })),
        new(
            LargeState, true, "What does the TOAST path cost? Needs a dataset seeded with LargeShare 1.", [], string.Empty, true,
            profile => profile.With(p => p.LargeShare = 1)),
        new(
            SlowHandler, false, "Does timer drift hold beside hung handlers, and are they abandoned (Plan 2 #2, P17)?",
            [
                HandlerArgument(nameof(LoadHandlerOptions.Mode), nameof(LoadHandlerMode.Ignore)),
                HandlerArgument(nameof(LoadHandlerOptions.Delay), AbandonedHandlerDelay.ToString()),
            ],
            string.Empty, true, profile => profile),
        new(
            Fairness, false, "Does one tenant's slow handler delay another tenant's jobs (Plan 2 #5)?",
            [
                HandlerArgument(nameof(LoadHandlerOptions.Mode), nameof(LoadHandlerMode.Slow)),
                HandlerArgument(nameof(LoadHandlerOptions.Delay), SlowHandlerDelay.ToString()),
                HandlerArgument($"{nameof(LoadHandlerOptions.Tenants)}:0", Population.TenantName(1)),
            ],
            string.Empty, true,
            profile => profile.With(p =>
            {
                p.HotTenant = Population.TenantName(1);
                p.HotTenantShare = HalfOfTheStarts;
            })),
        new(
            Outage, false, "What do the 503s, the pool recovery, the log volume and the frozen gauges look like (M4, M7)?", [],
            "not runnable on the local server (T10): load.ps1 refuses it; it needs a dedicated server", false, profile => profile),
        new(
            Telemetry, true, "What does export, sampling and the log file cost (final-fix notes)?",
            [SettingKeys.Argument(SettingKeys.TraceSampleRatio, SampledTraces.ToString(System.Globalization.CultureInfo.InvariantCulture))],
            "start the nodes once for each variant: export off, all signals at 100 %, traces sampled, log file off", true, profile => profile),
        new(
            Deploy, false, "How long does a 4 MiB deployment take, and what do 1000 versions of one key cost (Plan 2 M11, Plan 3 #5)?", [],
            "read the api node's memory before and after (Get-Process); the run writes deploy-result.json", true, profile => profile),
    ];

    public static IReadOnlyList<string> Names { get; } = [.. All.Select(scenario => scenario.Name)];

    public static IReadOnlyList<ScenarioInfo> Scenarios => All;

    /// <exception cref="ArgumentException">There is no scenario of that name.</exception>
    public static ScenarioInfo Get(string scenario) =>
        All.FirstOrDefault(info => info.Name == scenario)
        ?? throw new ArgumentException($"There is no scenario '{scenario}' (the scenarios are {string.Join(", ", Names)}).", nameof(scenario));

    public static LoadProfile Apply(string scenario, LoadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return Get(scenario).Apply(profile).Validated();
    }

    private static string HandlerArgument(string name, string value) => SettingKeys.Argument($"{LoadHandlerOptions.Section}:{name}", value);
}
