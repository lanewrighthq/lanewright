using Engine.LoadTests.Client;
using Engine.LoadTests.Driving;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Profiles;

namespace Engine.LoadTests.Workloads;

/// <summary>The rates of the actions at the profile's rate, and the shares of the routes (K105).</summary>
/// <param name="ExpectedTimerJob">What the workers produce by themselves a second: no action sends it, the process routes do.</param>
internal sealed record WorkloadRates(
    double Start,
    double CompleteAssigned,
    double CompleteGroup,
    double SetVariables,
    double Cancel,
    double ExpectedTimerJob,
    double ServiceRoute,
    double TimerRoute,
    double DirectRoute)
{
    /// <summary>What the generator sends a second: the commands of its own actions.</summary>
    public double ClientCommands => Start + CompleteAssigned + CompleteGroup + SetVariables + Cancel;
}

/// <summary>The mix of the spec as actions. <see cref="RatesFor"/> is the only place the mix is turned into rates.</summary>
internal static class Workload
{
    /// <summary>The names of the actions, as they appear in the result.</summary>
    public static class Names
    {
        public const string Start = "start";
        public const string CompleteAssigned = "complete-assigned";
        public const string CompleteGroup = "complete-group";
        public const string SetVariables = "set-variables";
        public const string Cancel = "cancel";
        public const string ListAssigned = "list-assigned";
        public const string ListGroup = "list-group";
        public const string GetInstance = "get-instance";
    }

    /// <summary>
    /// Clients cannot send timer and job commands; workers do. So the generator sends the starts, the completions and the other
    /// commands, and the routes of the started instances produce the timer and job commands: 0.8 of the starts take a worker route.
    /// </summary>
    public static WorkloadRates RatesFor(LoadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var rate = (double)profile.CommandsPerSecond;
        var mix = SpecTargets.Mix;
        var other = rate * mix.Other;
        var cancel = other * profile.CancelShareOfOther;
        var (service, timer, direct) = RouteSequence.SharesOf(profile);
        return new WorkloadRates(
            Start: rate * mix.Start,
            CompleteAssigned: rate * mix.Complete / 2,
            CompleteGroup: rate * mix.Complete / 2,
            SetVariables: other - cancel,
            Cancel: cancel,
            ExpectedTimerJob: rate * mix.TimerJob,
            ServiceRoute: (double)service,
            TimerRoute: (double)timer,
            DirectRoute: (double)direct);
    }

    /// <summary>Every call a second of the workload at the profile's rate: the commands of the generator, the lists and the reads. The self-check runs at this rate.</summary>
    public static double TotalRate(LoadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        return RatesFor(profile).ClientCommands + profile.AssigneeListsPerSecond + profile.GroupListsPerSecond + profile.InstanceReadsPerSecond;
    }

    /// <summary>The route of the <paramref name="startIndex"/>-th instance this run starts: the function the seeder uses (J2).</summary>
    public static string RouteFor(long startIndex, LoadProfile profile) => RouteSequence.ForInstance(startIndex, profile);

    /// <summary>The plans of the workload at the profile's rate, scaled by <paramref name="factor"/> (a step of a ramp).</summary>
    public static IReadOnlyList<ActionPlan> PlansFor(LoadProfile profile, EngineClient client, TaskFeed feed, Population population, double factor = 1)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var rates = RatesFor(profile);
        var actions = new Actions(profile, client, feed, population);
        var plans = new List<ActionPlan>
        {
            new(Names.Start, ActionClass.Command, rates.Start * factor, actions.StartAsync),
            new(Names.CompleteAssigned, ActionClass.Command, rates.CompleteAssigned * factor, actions.CompleteAssignedAsync),
            new(Names.CompleteGroup, ActionClass.Composite, rates.CompleteGroup * factor, actions.CompleteGroupAsync),
            new(Names.SetVariables, ActionClass.Command, rates.SetVariables * factor, actions.SetVariablesAsync),
            new(Names.Cancel, ActionClass.Command, rates.Cancel * factor, actions.CancelAsync),
            new(Names.ListAssigned, ActionClass.Read, profile.AssigneeListsPerSecond * factor, feed.PollAssignedAsync),
            new(Names.ListGroup, ActionClass.Read, profile.GroupListsPerSecond * factor, feed.PollGroupAsync),
            new(Names.GetInstance, ActionClass.Read, profile.InstanceReadsPerSecond * factor, actions.GetInstanceAsync),
        };
        return [.. plans.Where(plan => plan.RatePerSecond > 0)];
    }
}
