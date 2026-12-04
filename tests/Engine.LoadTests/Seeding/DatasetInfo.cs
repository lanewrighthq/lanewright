using System.Globalization;
using Engine.LoadTests.Populations;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Results;

namespace Engine.LoadTests.Seeding;

/// <summary>What a database holds of the seeded dataset, as counted or estimated.</summary>
/// <param name="Estimated">
/// The numbers are the planner's estimates: <c>AtReview</c> then holds the estimate of all tasks and <c>AtApprove</c> is 0,
/// because an estimate cannot tell the two tasks apart; only the sum is compared.
/// </param>
internal sealed record DatasetCounts(long Instances, long AtReview, long AtApprove, bool Estimated = false);

/// <summary>
/// The facts of a seeded dataset, kept beside the database (<c>artifacts/load/datasets/&lt;database&gt;.json</c>): a run starts only
/// from a database that matches them (review focus 2).
/// </summary>
/// <param name="LargeShare">
/// The share of instances seeded with the large payload: <c>large-state</c> needs a dataset seeded with 1, the other scenarios one
/// seeded with the profile's share. A file written before this member existed reads as 0 and matches no profile that seeds large states.
/// </param>
/// <param name="PopulationLayout">
/// The <see cref="Population.Layout"/> the dataset was seeded with. A file written before this member existed reads as 1, the layout
/// in which stage and large state followed the tenant: the new starts of a run would not be planned like the seeded instances.
/// </param>
internal sealed record DatasetInfo(
    string Profile,
    long Instances,
    long AtReview,
    long AtApprove,
    DateTimeOffset SeededAt,
    string Commit,
    bool Used,
    double LargeShare = 0,
    int PopulationLayout = 1)
{
    /// <returns>One sentence per fact that differs; empty when the dataset is what the profile says and unused.</returns>
    public static IReadOnlyList<string> Check(DatasetInfo? info, LoadProfile profile, DatasetCounts counts, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(counts);

        if (info is null)
        {
            return ["There is no dataset file for this database: it was not seeded by the load tool, or the seed did not finish."];
        }

        var problems = new List<string>();
        if (info.Profile != profile.Name)
        {
            problems.Add($"The dataset was seeded for the profile '{info.Profile}', not '{profile.Name}'.");
        }

        if (info.Instances != profile.ActiveInstances)
        {
            problems.Add($"The dataset has {Number(info.Instances)} instances; the profile '{profile.Name}' asks for {Number(profile.ActiveInstances)}.");
        }

        if (info.LargeShare != profile.LargeShare)
        {
            problems.Add(
                $"The dataset was seeded with a large-state share of {info.LargeShare.ToString(CultureInfo.InvariantCulture)}; the run asks for {profile.LargeShare.ToString(CultureInfo.InvariantCulture)}.");
        }

        if (info.PopulationLayout != Population.Layout)
        {
            problems.Add(
                $"The dataset was seeded with population layout {info.PopulationLayout}; this tool plans layout {Population.Layout} (stage and large state no longer follow the tenant): seed the template again.");
        }

        if (info.Used)
        {
            problems.Add("The dataset was used by an earlier run (it is no longer the seeded state): clone the template again.");
        }

        var age = now - info.SeededAt;
        if (age > profile.DatasetMaxAge)
        {
            problems.Add(
                $"The dataset is {age.TotalDays:0.#} days old; the age limit is {profile.DatasetMaxAge.TotalDays:0.#} days, after which its 30-day boundary timers are close to due.");
        }

        problems.AddRange(counts.Estimated ? CompareEstimate(info, counts) : CompareExact(info, counts));
        return problems;
    }

    private static IEnumerable<string> CompareExact(DatasetInfo info, DatasetCounts counts)
    {
        if (counts.Instances != info.Instances)
        {
            yield return $"The tables hold {Number(counts.Instances)} instances; the dataset file says {Number(info.Instances)}.";
        }

        if (counts.AtReview != info.AtReview)
        {
            yield return $"The tables hold {Number(counts.AtReview)} tasks at review; the dataset file says {Number(info.AtReview)}.";
        }

        if (counts.AtApprove != info.AtApprove)
        {
            yield return $"The tables hold {Number(counts.AtApprove)} tasks at approve; the dataset file says {Number(info.AtApprove)}.";
        }
    }

    private static IEnumerable<string> CompareEstimate(DatasetInfo info, DatasetCounts counts)
    {
        if (!WithinTolerance(counts.Instances, info.Instances))
        {
            yield return $"The planner estimates {Number(counts.Instances)} instances; the dataset file says {Number(info.Instances)} (tolerance {RunRules.EstimateTolerance:P0}).";
        }

        var tasks = counts.AtReview + counts.AtApprove;
        var seeded = info.AtReview + info.AtApprove;
        if (!WithinTolerance(tasks, seeded))
        {
            yield return $"The planner estimates {Number(tasks)} tasks; the dataset file says {Number(seeded)} (tolerance {RunRules.EstimateTolerance:P0}).";
        }
    }

    private static bool WithinTolerance(long estimate, long seeded) =>
        Math.Abs(estimate - seeded) <= seeded * RunRules.EstimateTolerance;

    private static string Number(long value) => value.ToString("N0", CultureInfo.InvariantCulture);
}
