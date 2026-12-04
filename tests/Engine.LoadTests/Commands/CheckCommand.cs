using Engine.LoadTests.Profiles;
using Engine.LoadTests.Results;
using Engine.LoadTests.Running;

namespace Engine.LoadTests.Commands;

/// <summary>
/// <c>check --Load:Result=&lt;file&gt;</c>: reads a stored result again, applies today's validity rules and spec verdicts to its numbers and
/// prints the report. It reads nothing from a database or a node. Exit codes are those of <c>run</c>.
/// </summary>
internal static class CheckCommand
{
    public const string ResultFileSetting = $"{LoadProfile.Section}:Result";

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        var path = ToolSettings.From(args).Required(ResultFileSetting);
        var stored = ResultFile.Deserialize(await File.ReadAllTextAsync(path, ct));
        var problems = Validity.Check(stored);
        var checkedResult = stored with { Problems = problems, Verdicts = problems.Count == 0 ? Verdicts.Spec(stored) : [] };
        await Console.Out.WriteLineAsync(MarkdownReport.Write(checkedResult));
        return RunOrchestrator.ExitCodeOf(checkedResult);
    }
}
