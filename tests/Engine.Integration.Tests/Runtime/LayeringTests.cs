using System.Runtime.CompilerServices;

namespace Engine.Integration.Tests.Runtime;

/// <summary>
/// Only the persistence layer talks to the database (K4, final review I2): the runtime, the API and the host reach it
/// through its stores.
/// </summary>
public class LayeringTests
{
    // Only the host wiring builds the data source the persistence layer runs on.
    private static readonly string[] RuntimeAllowed = [Path.Combine("Hosting", "EngineServiceCollectionExtensions.cs")];

    private static string Sources(string project, [CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", "src", project));

    private static IEnumerable<string> SourceFiles(string root) => Directory
        .EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
        .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    // The project's sources use no database client, apart from the files in `allowed` (paths below the project).
    private static void AssertNoDirectDatabaseAccess(string project, string[] allowed)
    {
        var root = Sources(project);
        var offenders = SourceFiles(root)
            .Where(file => !allowed.Contains(Path.GetRelativePath(root, file)))
            .Where(file => File.ReadAllText(file) is var text
                && (text.Contains("using Npgsql", StringComparison.Ordinal)
                    || text.Contains("using Dapper", StringComparison.Ordinal)
                    || text.Contains("PostgresException", StringComparison.Ordinal)
                    || text.Contains("_pkey", StringComparison.Ordinal)))
            .Select(file => Path.GetRelativePath(root, file))
            .ToList();

        Assert.True(Directory.Exists(root), root);
        Assert.Empty(offenders);
    }

    // D14: Dapper's own extension methods are called only inside Pg, whose static constructor sets the UTC handling up.
    [Fact]
    public void Persistence_calls_Dapper_only_through_Pg()
    {
        var root = Sources("Engine.Persistence");
        var offenders = SourceFiles(root)
            .Where(file => Path.GetFileName(file) != "Pg.cs")
            .Where(file => System.Text.RegularExpressions.Regex.IsMatch(
                File.ReadAllText(file), @"\bconnection\.(Query|QuerySingle|QueryFirst|Execute)\w*Async"))
            .Select(file => Path.GetRelativePath(root, file))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Runtime_uses_no_Npgsql_type_outside_the_host_wiring() =>
        AssertNoDirectDatabaseAccess("Engine.Runtime", RuntimeAllowed);

    [Fact]
    public void Api_and_host_use_no_database_client_directly()
    {
        AssertNoDirectDatabaseAccess("Engine.Api", []);
        AssertNoDirectDatabaseAccess("Engine.Host", []);
    }

    // Q9: logging goes through ILogger everywhere; Serilog, which writes the log file, is the host's own.
    [Theory]
    [InlineData("Engine.Core")]
    [InlineData("Engine.Expressions")]
    [InlineData("Engine.Persistence")]
    [InlineData("Engine.Runtime")]
    [InlineData("Engine.Api")]
    public void Only_the_host_uses_Serilog(string project)
    {
        var root = Sources(project);
        var references = System.Xml.Linq.XDocument.Load(Path.Combine(root, $"{project}.csproj")).Descendants("PackageReference")
            .Select(reference => (string?)reference.Attribute("Include"));
        var users = SourceFiles(root)
            .Where(file => File.ReadAllText(file).Contains("using Serilog", StringComparison.Ordinal))
            .Select(file => Path.GetRelativePath(root, file));

        Assert.DoesNotContain(references, reference => reference?.StartsWith("Serilog", StringComparison.Ordinal) == true);
        Assert.Empty(users);
    }

    [Theory]
    [InlineData("Engine.Api")]
    [InlineData("Engine.Host")]
    public void Api_and_host_reference_no_database_package(string project)
    {
        var projectFile = Path.Combine(Sources(project), $"{project}.csproj");

        var references = System.Xml.Linq.XDocument.Load(projectFile).Descendants("PackageReference")
            .Select(reference => (string?)reference.Attribute("Include"))
            .ToList();

        Assert.DoesNotContain("Npgsql", references);
        Assert.DoesNotContain("Dapper", references);
    }
}
