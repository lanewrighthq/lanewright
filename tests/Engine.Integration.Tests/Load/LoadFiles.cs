namespace Engine.Integration.Tests.Load;

/// <summary>Reads the files of the load tool's source folder, which the build does not copy.</summary>
internal static class LoadFiles
{
    private const string SolutionFile = "BpmnEngine.slnx";
    private const string ToolFolder = "tests/Engine.LoadTests";

    public static string Read(string pathInTool) => File.ReadAllText(PathOf(pathInTool));

    public static string PathOf(string pathInTool)
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, SolutionFile)))
            {
                return Path.Combine(folder.FullName, ToolFolder, pathInTool);
            }
        }

        throw new InvalidOperationException($"{SolutionFile} was not found above {AppContext.BaseDirectory}.");
    }
}
