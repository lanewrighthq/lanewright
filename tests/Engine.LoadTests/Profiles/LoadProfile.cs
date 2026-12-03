using System.Xml;
using Engine.LoadTests.Resources;
using Engine.Runtime;
using Microsoft.Extensions.Configuration;

namespace Engine.LoadTests.Profiles;

/// <summary>How a result is labelled (D5): only a <c>reference</c> run may say the spec target is met.</summary>
internal static class Labels
{
    public const string Indicative = "indicative";
    public const string Reference = "reference";
}

/// <summary>
/// The shape of a run and of the dataset it starts from. The two profile files (<c>full.json</c>, <c>ci.json</c>) are the
/// only place these numbers are typed; <c>--Load:Key=Value</c> arguments replace a value for one invocation.
/// </summary>
internal sealed class LoadProfile
{
    public const string Section = "Load";
    public const string Full = "full";
    public const string Ci = "ci";

    private const string Owner = "load profile";

    public string Name { get; set; } = "";

    public string Label { get; set; } = Labels.Indicative;

    public int Tenants { get; set; }

    public int UsersPerTenant { get; set; }

    /// <summary>How many group names there are; the same names in every tenant (K78).</summary>
    public int Groups { get; set; }

    public int GroupsPerUser { get; set; }

    public int ActiveInstances { get; set; }

    /// <summary>Whether a run counts the dataset with <c>count(*)</c> (small datasets) or reads the planner estimates (large ones).</summary>
    public bool ExactDatasetCounts { get; set; }

    /// <summary>How many instances the seeder starts at once.</summary>
    public int SeedParallelism { get; set; }

    public int PayloadBytes { get; set; }

    public int LargePayloadBytes { get; set; }

    public double LargeShare { get; set; }

    public int CommandsPerSecond { get; set; }

    /// <summary>The share of the timer and job commands that are service jobs; the rest are timers.</summary>
    public double ServiceShareOfTimerJob { get; set; }

    /// <summary>The share of the "other" commands that cancel an instance; the rest set variables.</summary>
    public double CancelShareOfOther { get; set; }

    /// <summary>The ISO 8601 duration of the intermediate timer of the timer route.</summary>
    public string TimerDelay { get; set; } = "PT2S";

    public int AssigneeListsPerSecond { get; set; }

    public int GroupListsPerSecond { get; set; }

    public int InstanceReadsPerSecond { get; set; }

    public double EndedInstanceReadShare { get; set; }

    /// <summary>Empty: one window at the rate of the profile; the <c>ramp</c> scenario sets factors.</summary>
    public IReadOnlyList<double> RateSteps { get; set; } = [];

    public TimeSpan WarmUp { get; set; }

    public TimeSpan Duration { get; set; }

    public TimeSpan TimelineInterval { get; set; }

    public bool IdempotencyKeys { get; set; }

    /// <summary>How many calls (or commands) a p99 needs before a verdict judges it: with fewer, the p99 is nearly the maximum, and the verdict says "insufficient".</summary>
    public int MinVerdictSamples { get; set; }

    /// <summary>Starts only the process with ten parallel branches (the <c>contention</c> scenario).</summary>
    public bool ParallelStartsOnly { get; set; }

    /// <summary>The tenant that gets <see cref="HotTenantShare"/> of the starts (the <c>fairness</c> scenario).</summary>
    public string HotTenant { get; set; } = "";

    /// <summary>The share of the starts of <see cref="HotTenant"/>; 0 is none.</summary>
    public double HotTenantShare { get; set; }

    public int MaxInFlight { get; set; }

    public int HttpConnections { get; set; }

    /// <summary>How old a dataset may be: its boundary timers are 30 days long, so an older one is about to have due timers.</summary>
    public TimeSpan DatasetMaxAge { get; set; }

    /// <summary>The profile of that name, with the <c>--Load:Key=Value</c> arguments applied.</summary>
    /// <exception cref="ArgumentException">There is no such profile, or a value is out of range; the message names it.</exception>
    public static LoadProfile Read(string name, params string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);

        using var file = EmbeddedFiles.TryOpen($"{name}.json")
            ?? throw new ArgumentException($"There is no load profile '{name}' (the profiles are '{Full}' and '{Ci}').", nameof(name));
        var configuration = new ConfigurationBuilder().AddJsonStream(file).AddCommandLine(args).Build();
        var profile = configuration.GetSection(Section).Get<LoadProfile>()
            ?? throw new ArgumentException($"The load profile '{name}' is empty.", nameof(name));
        OptionChecks.Require(profile.Name == name, Owner, $"The file {name}.json names the profile '{profile.Name}'.");
        return profile.Validated();
    }

    /// <summary>A validated copy of this profile with <paramref name="change"/> applied: the profile itself never changes.</summary>
    /// <exception cref="ArgumentException">The changed profile has a value out of range.</exception>
    internal LoadProfile With(Action<LoadProfile> change)
    {
        ArgumentNullException.ThrowIfNull(change);

        // Every member is a value, a string or a list that is replaced and never edited, so a shallow copy is a copy.
        var copy = (LoadProfile)MemberwiseClone();
        change(copy);
        return copy.Validated();
    }

    /// <summary>This profile, if every value is in range on its own.</summary>
    /// <exception cref="ArgumentException">A value is out of range; the message names it.</exception>
    internal LoadProfile Validated()
    {
        Positive(Tenants, nameof(Tenants));
        Positive(UsersPerTenant, nameof(UsersPerTenant));
        Positive(Groups, nameof(Groups));
        Positive(GroupsPerUser, nameof(GroupsPerUser));
        Positive(ActiveInstances, nameof(ActiveInstances));
        Positive(SeedParallelism, nameof(SeedParallelism));
        Positive(PayloadBytes, nameof(PayloadBytes));
        Positive(LargePayloadBytes, nameof(LargePayloadBytes));
        Positive(CommandsPerSecond, nameof(CommandsPerSecond));
        Positive(MaxInFlight, nameof(MaxInFlight));
        Positive(MinVerdictSamples, nameof(MinVerdictSamples));
        Positive(HttpConnections, nameof(HttpConnections));
        OptionChecks.Require(!string.IsNullOrWhiteSpace(Name), Owner, "Name must not be blank.");
        OptionChecks.Require(
            Label is Labels.Indicative or Labels.Reference, Owner, $"Label must be '{Labels.Indicative}' or '{Labels.Reference}', not '{Label}'.");
        OptionChecks.Require(GroupsPerUser <= Groups, Owner, $"GroupsPerUser ({GroupsPerUser}) cannot be more than Groups ({Groups}).");
        OptionChecks.Require(
            LargePayloadBytes >= PayloadBytes, Owner, $"LargePayloadBytes ({LargePayloadBytes}) must not be below PayloadBytes ({PayloadBytes}).");
        Share(LargeShare, nameof(LargeShare));
        Share(ServiceShareOfTimerJob, nameof(ServiceShareOfTimerJob));
        Share(CancelShareOfOther, nameof(CancelShareOfOther));
        Share(EndedInstanceReadShare, nameof(EndedInstanceReadShare));
        Share(HotTenantShare, nameof(HotTenantShare));
        OptionChecks.Require(HotTenantShare == 0 || !string.IsNullOrWhiteSpace(HotTenant), Owner, "HotTenant must name a tenant when HotTenantShare is above 0.");
        NotNegative(AssigneeListsPerSecond, nameof(AssigneeListsPerSecond));
        NotNegative(GroupListsPerSecond, nameof(GroupListsPerSecond));
        NotNegative(InstanceReadsPerSecond, nameof(InstanceReadsPerSecond));
        OptionChecks.Require(RateSteps.All(step => step > 0), Owner, "Every RateSteps factor must be positive.");
        OptionChecks.Require(WarmUp >= TimeSpan.Zero, Owner, $"WarmUp ({WarmUp}) must not be negative.");
        OptionChecks.Require(Duration > TimeSpan.Zero, Owner, $"Duration ({Duration}) must be positive.");
        OptionChecks.Require(TimelineInterval > TimeSpan.Zero, Owner, $"TimelineInterval ({TimelineInterval}) must be positive.");
        OptionChecks.Require(DatasetMaxAge > TimeSpan.Zero, Owner, $"DatasetMaxAge ({DatasetMaxAge}) must be positive.");
        OptionChecks.Require(IsDuration(TimerDelay), Owner, $"TimerDelay '{TimerDelay}' must be an ISO 8601 duration such as PT2S.");
        return this;
    }

    private static bool IsDuration(string text)
    {
        try
        {
            return XmlConvert.ToTimeSpan(text) > TimeSpan.Zero;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static void Positive(int value, string name) =>
        OptionChecks.Require(value >= 1, Owner, $"{name} must be at least 1, not {value}.");

    private static void NotNegative(int value, string name) =>
        OptionChecks.Require(value >= 0, Owner, $"{name} must not be negative, not {value}.");

    private static void Share(double value, string name) =>
        OptionChecks.Require(value is >= 0 and <= 1, Owner, $"{name} must be from 0 to 1, not {value}.");
}
