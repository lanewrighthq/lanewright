using System.Globalization;
using Engine.LoadTests.Disk;
using Engine.LoadTests.Profiles;

namespace Engine.LoadTests.Commands;

/// <summary>
/// <c>budget check</c>: exit 0 when what the step adds, the growth of the run databases and the log headroom fit the disk budget and the
/// free space of the data drive, 2 when they do not (the messages say by how much).
/// <c>budget seed</c>: the same check for a seed, whose added bytes are planned from the profile as the seed reads it (the same
/// <c>--Load:</c> arguments), so that an override of the size or of the large-state share is in the plan.
/// <c>budget project</c>: the size of a dataset of the target size, from a measured one.
/// </summary>
internal static class BudgetCommand
{
    public const string UsedBytes = "Budget:UsedBytes";
    public const string AddedBytes = "Budget:AddedBytes";
    public const string RunDatabasesAfter = "Budget:RunDatabasesAfter";
    public const string RunGrowthBytes = "Budget:RunGrowthBytes";
    public const string WalBytes = "Budget:WalBytes";
    public const string WalCapBytes = "Budget:WalCapBytes";
    public const string FreeBytes = "Budget:FreeBytes";
    public const string LimitGb = "Budget:LimitGb";
    public const string MeasuredBytes = "Budget:MeasuredBytes";
    public const string FixedBytes = "Budget:FixedBytes";
    public const string MeasuredInstances = "Budget:MeasuredInstances";
    public const string TargetInstances = "Budget:TargetInstances";
    public const string BytesPerInstance = "Budget:BytesPerInstance";
    public const string MeasuredLargeShare = "Budget:MeasuredLargeShare";
    public const string BytesPerLargeState = "Budget:BytesPerLargeState";

    private const string CheckVerb = "check";
    private const string SeedVerb = "seed";
    private const string ProjectVerb = "project";

    public static Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            throw new ArgumentException($"budget needs a sub-verb: {CheckVerb}, {SeedVerb} or {ProjectVerb}.");
        }

        var rest = args[1..];
        var settings = ToolSettings.From(rest);
        return Task.FromResult(args[0] switch
        {
            CheckVerb => Check(settings, settings.RequiredNumber(AddedBytes)),
            SeedVerb => Check(settings, SeedBytes(settings, rest)),
            ProjectVerb => Project(settings),
            _ => throw new ArgumentException($"budget has no sub-verb '{args[0]}': use {CheckVerb}, {SeedVerb} or {ProjectVerb}."),
        });
    }

    /// <summary>What the seed of the profile named in <paramref name="args"/>, with its overrides, adds to the disk.</summary>
    /// <exception cref="ArgumentException">A setting is missing, or the profile is not valid.</exception>
    internal static long SeedBytes(ToolSettings settings, string[] args)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var profile = LoadProfile.Read(settings.Required(ToolSettings.ProfileName), args);
        var bytes = DiskBudget.SeedBytes(
            profile.ActiveInstances,
            profile.LargeShare,
            settings.RequiredNumber(BytesPerInstance),
            settings.RequiredShare(MeasuredLargeShare),
            settings.RequiredNumber(BytesPerLargeState));
        Console.WriteLine(
            $"The seed plans {profile.ActiveInstances:N0} instances of profile '{profile.Name}' with a large-state share of {profile.LargeShare.ToString(CultureInfo.InvariantCulture)}: {DiskBudget.Gb(bytes)} GB.");
        return bytes;
    }

    private static int Check(ToolSettings settings, long addedBytes)
    {
        var planned = DiskBudget.Planned(
            addedBytes,
            settings.RequiredNumber(RunDatabasesAfter),
            settings.RequiredNumber(RunGrowthBytes),
            settings.RequiredNumber(WalBytes),
            settings.RequiredNumber(WalCapBytes));
        var budget = DiskBudget.Check(settings.RequiredNumber(UsedBytes), planned, settings.RequiredNumber(LimitGb) * DiskBudget.BytesPerGb);
        var drive = DiskBudget.CheckFree(settings.RequiredNumber(FreeBytes), planned);
        Console.WriteLine(budget.Message);
        Console.WriteLine(drive.Message);
        return budget.Fits && drive.Fits ? LoadProgram.Done : LoadProgram.Refused;
    }

    private static int Project(ToolSettings settings)
    {
        var bytes = DiskBudget.Project(
            settings.RequiredNumber(MeasuredBytes),
            settings.RequiredNumber(FixedBytes),
            settings.RequiredNumber(MeasuredInstances),
            settings.RequiredNumber(TargetInstances));
        Console.WriteLine($"{bytes} bytes ({DiskBudget.Gb(bytes)} GB)");
        return LoadProgram.Done;
    }
}
