using Engine.LoadTests.Disk;

namespace Engine.LoadTests.Commands;

/// <summary>
/// <c>budget check</c>: exit 0 when what the step adds, the growth of the run databases and the log headroom fit the disk budget, 2 when it does not (the message says by how much).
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
    public const string LimitGb = "Budget:LimitGb";
    public const string MeasuredBytes = "Budget:MeasuredBytes";
    public const string FixedBytes = "Budget:FixedBytes";
    public const string MeasuredInstances = "Budget:MeasuredInstances";
    public const string TargetInstances = "Budget:TargetInstances";

    private const string CheckVerb = "check";
    private const string ProjectVerb = "project";

    public static Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0)
        {
            throw new ArgumentException($"budget needs a sub-verb: {CheckVerb} or {ProjectVerb}.");
        }

        var settings = ToolSettings.From(args[1..]);
        return Task.FromResult(args[0] switch
        {
            CheckVerb => Check(settings),
            ProjectVerb => Project(settings),
            _ => throw new ArgumentException($"budget has no sub-verb '{args[0]}': use {CheckVerb} or {ProjectVerb}."),
        });
    }

    private static int Check(ToolSettings settings)
    {
        var planned = DiskBudget.Planned(
            settings.RequiredNumber(AddedBytes),
            settings.RequiredNumber(RunDatabasesAfter),
            settings.RequiredNumber(RunGrowthBytes),
            settings.RequiredNumber(WalBytes),
            settings.RequiredNumber(WalCapBytes));
        var verdict = DiskBudget.Check(settings.RequiredNumber(UsedBytes), planned, settings.RequiredNumber(LimitGb) * DiskBudget.BytesPerGb);
        Console.WriteLine(verdict.Message);
        return verdict.Fits ? LoadProgram.Done : LoadProgram.Refused;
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
