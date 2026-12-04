using Engine.LoadTests.Processes;
using Engine.LoadTests.Profiles;

namespace Engine.LoadTests.Populations;

/// <summary>
/// Which route the <c>k</c>-th started instance takes between <c>review</c> and <c>approve</c> (J2): the one function that
/// the seeder and the workload's new starts both use. The shares come from the mix of the spec: the timer and job commands
/// are 20 % of the commands and the completions of <c>review</c> are 25 %, so 0.8 of the starts take a worker route.
/// </summary>
internal static class RouteSequence
{
    /// <summary>
    /// The route of the <paramref name="index"/>-th instance, counted per tenant: instance <c>index</c> belongs to tenant
    /// <c>index % Tenants</c> (<see cref="Population.PlanFor"/>), and the route sequence's period (five) divides the tenant count, so a
    /// sequence over the plain index gave every instance of a tenant the same route. The feed works through the users tenant by tenant,
    /// and a run then saw minutes of one route only (no timer or job command at all in the first steps of a ramp).
    /// </summary>
    public static string ForInstance(long index, LoadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return For(index / profile.Tenants, profile);
    }

    public static string For(long index, LoadProfile profile)
    {
        var shares = SharesOf(profile);
        if (Shares.Hit(index, shares.Service, 1m))
        {
            return LoadProcesses.Routes.Service;
        }

        // The timer share is of the instances that are not service ones, so each route is exact over any prefix.
        var others = index - Shares.CountOf(index, shares.Service);
        return Shares.Hit(others, shares.Timer, 1m - shares.Service) ? LoadProcesses.Routes.Timer : LoadProcesses.Routes.Direct;
    }

    /// <summary>The share of the starts that take each route, as the mix of the spec and the profile give it.</summary>
    internal static (decimal Service, decimal Timer, decimal Direct) SharesOf(LoadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);

        // Half of the 50 % completions are of the review task, so a start is followed by a quarter of the commands.
        var viaWorker = (decimal)SpecTargets.Mix.TimerJob / ((decimal)SpecTargets.Mix.Complete / 2);
        if (viaWorker > 1m)
        {
            throw new InvalidOperationException(
                $"The mix asks for {viaWorker:P0} of the starts to take a worker route; the shares of SpecTargets.Mix cannot be met.");
        }

        var service = viaWorker * (decimal)profile.ServiceShareOfTimerJob;
        return (service, viaWorker - service, 1m - viaWorker);
    }
}
