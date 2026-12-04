using System.Globalization;

namespace Engine.LoadTests.Disk;

/// <param name="Fits">Whether the planned growth stays inside the budget.</param>
internal sealed record BudgetVerdict(bool Fits, long ProjectedBytes, long RemainingBytes, string Message);

/// <summary>
/// The disk the load environment may take (T4). The budget is one named setting of <c>env/load.ps1</c>; the script measures what
/// is used and what a seed or a clone would add, and asks here before it starts either.
/// </summary>
internal static class DiskBudget
{
    /// <summary>A gigabyte of the budget is 2^30 bytes, as the disk size of Windows is told.</summary>
    public const long BytesPerGb = 1L << 30;

    /// <exception cref="ArgumentOutOfRangeException">A number is negative, or the budget is not positive.</exception>
    public static BudgetVerdict Check(long usedBytes, long plannedBytes, long budgetBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(usedBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(plannedBytes);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(budgetBytes, 0);

        var projected = usedBytes + plannedBytes;
        var fits = projected <= budgetBytes;
        var message = fits
            ? $"Within the disk budget: {Gb(projected)} of {Gb(budgetBytes)} GB (used {Gb(usedBytes)} + planned {Gb(plannedBytes)})."
            : $"Over the disk budget: {Gb(projected)} GB would be used (used {Gb(usedBytes)} + planned {Gb(plannedBytes)}), the budget is {Gb(budgetBytes)} GB.";
        return new BudgetVerdict(fits, projected, budgetBytes - projected, message);
    }

    /// <summary>
    /// The budget is not the only limit: the drive of the server's data directory must also have room for what the step plans,
    /// because the server is shared (T10) and its other databases take from the same drive.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A number is negative.</exception>
    public static BudgetVerdict CheckFree(long freeBytes, long plannedBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(freeBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(plannedBytes);

        var fits = plannedBytes <= freeBytes;
        var message = fits
            ? $"The data drive has room: planned {Gb(plannedBytes)} of {Gb(freeBytes)} GB free."
            : $"The data drive is too small: planned {Gb(plannedBytes)} GB, {Gb(freeBytes)} GB free.";
        return new BudgetVerdict(fits, plannedBytes, freeBytes - plannedBytes, message);
    }

    /// <summary>
    /// What a step will hold beyond what is on disk now: the bytes it adds, the growth every run database still has in front of it,
    /// and the log that may still fill up to its cap. A step that fits today but not once its run has written is refused here.
    /// </summary>
    /// <param name="addedBytes">What the step itself adds: the new clone, or the seeded dataset.</param>
    /// <param name="runDatabasesAfter">How many run databases (clones, not templates) exist once the step is done.</param>
    /// <param name="runGrowthBytes">What one run adds to its database: its history, summaries and dead rows.</param>
    /// <param name="walBytes">The write-ahead log on disk now, which the used bytes already hold.</param>
    /// <param name="walCapBytes">The most the log may take (<c>max_wal_size</c>).</param>
    public static long Planned(long addedBytes, long runDatabasesAfter, long runGrowthBytes, long walBytes, long walCapBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(addedBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(runDatabasesAfter);
        ArgumentOutOfRangeException.ThrowIfNegative(runGrowthBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(walBytes);
        ArgumentOutOfRangeException.ThrowIfNegative(walCapBytes);

        return checked(addedBytes + (runDatabasesAfter * runGrowthBytes) + Math.Max(0, walCapBytes - walBytes));
    }

    /// <summary>
    /// What a seed adds: the measured bytes per instance, plus the large states beyond the share that measurement was made with.
    /// A share below the measured one plans the measured size (the safe side).
    /// </summary>
    /// <param name="bytesPerInstance">What an instance took in a measured seed, history included.</param>
    /// <param name="measuredLargeShare">The large-state share of that measured seed.</param>
    /// <param name="bytesPerLargeState">What a large state adds to an instance over a normal one.</param>
    /// <exception cref="ArgumentOutOfRangeException">A number is negative, or a share is not from 0 to 1.</exception>
    public static long SeedBytes(long instances, double largeShare, long bytesPerInstance, double measuredLargeShare, long bytesPerLargeState)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(instances);
        ArgumentOutOfRangeException.ThrowIfNegative(bytesPerInstance);
        ArgumentOutOfRangeException.ThrowIfNegative(bytesPerLargeState);
        ArgumentOutOfRangeException.ThrowIfNegative(largeShare);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(largeShare, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(measuredLargeShare);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(measuredLargeShare, 1);

        var extraLarge = (long)Math.Ceiling(instances * Math.Max(0, largeShare - measuredLargeShare));
        return checked((instances * bytesPerInstance) + (extraLarge * bytesPerLargeState));
    }

    /// <summary>The size of a dataset of <paramref name="targetInstances"/>, from a measured one: the fixed part stays, the rest grows linearly.</summary>
    /// <param name="measuredBytes">The size of the measured database.</param>
    /// <param name="fixedBytes">The size of the same database with no instances (the schema, the partitions).</param>
    /// <exception cref="ArgumentOutOfRangeException">The measurement is empty or smaller than its fixed part.</exception>
    public static long Project(long measuredBytes, long fixedBytes, long measuredInstances, long targetInstances)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(measuredInstances, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(targetInstances, 1);
        ArgumentOutOfRangeException.ThrowIfNegative(fixedBytes);
        ArgumentOutOfRangeException.ThrowIfLessThan(measuredBytes, fixedBytes);

        return checked(fixedBytes + ((measuredBytes - fixedBytes) * targetInstances / measuredInstances));
    }

    /// <summary>Gigabytes with one decimal, in the invariant culture.</summary>
    public static string Gb(long bytes) => ((double)bytes / BytesPerGb).ToString("0.0", CultureInfo.InvariantCulture);
}
