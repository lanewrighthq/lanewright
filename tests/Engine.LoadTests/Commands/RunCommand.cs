using Engine.LoadTests.Hosting;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Running;

namespace Engine.LoadTests.Commands;

/// <summary>
/// <c>run &lt;scenario&gt;</c>: drives the nodes with the open-loop workload and writes the result and the report under the artifacts
/// directory. Exit code 0 when every verdict passed, 1 when one failed, 2 when the run was refused or is not valid.
/// </summary>
internal static class RunCommand
{
    public const string ApiUrls = "Load:ApiUrls";
    public const string HostUrls = "Load:HostUrls";
    public const string Server = "Load:Server";
    public const string Topology = "Load:Topology";
    public const string RunId = "Load:RunId";

    private const string DefaultServer = "native";
    private const string DefaultTopology = "not stated";

    public static async Task<int> RunAsync(string[] args, CancellationToken ct)
    {
        if (args.Length == 0 || args[0].StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"run needs a scenario as its first argument: {string.Join(", ", ScenarioCatalog.Names)}.");
        }

        var scenario = args[0];
        var rest = args[1..];
        var settings = ToolSettings.From(rest);
        var apiNodes = Urls(settings.Required(ApiUrls));
        var inputs = new RunInputs(
            settings.Required(ToolSettings.ConnectionString),
            settings.Required(ToolSettings.ArtifactsDirectory),
            settings.Required(ToolSettings.Commit),
            scenario,
            settings.Optional(ToolSettings.ProfileName),
            rest,
            apiNodes,
            settings.Optional(HostUrls) is { Length: > 0 } hosts ? Urls(hosts) : apiNodes,
            LoadTokens.FromConfiguration(settings.Configuration),
            settings.Optional(Server) ?? DefaultServer,
            settings.Optional(Topology) ?? DefaultTopology,
            settings.Optional(RunId));
        return (await RunOrchestrator.RunAsync(inputs, Console.Out, ct)).ExitCode;
    }

    /// <exception cref="ArgumentException">A part is not an absolute http address, or not a loopback one: the tokens of a run go there.</exception>
    private static List<Uri> Urls(string text) => [.. Addresses.Split(text).Select(Parse)];

    private static Uri Parse(string part)
    {
        if (!Uri.TryCreate(part, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"'{part}' is not an absolute http address.");
        }

        return Addresses.IsLoopback(part)
            ? uri
            : throw new ArgumentException($"'{part}' is not a loopback address: a run sends its tokens to loopback nodes only.");
    }
}
