using Engine.LoadTests.Hosting;
using Engine.LoadTests.Profiles;
using Engine.LoadTests.Results;
using Engine.LoadTests.Running;

namespace Engine.LoadTests.Commands;

/// <summary>
/// <c>run &lt;scenario&gt;</c>: drives the nodes with the open-loop workload and writes the result and the report under the artifacts
/// directory. Exit code 0 when every verdict passed, 1 when one failed, 2 when the run was refused or is not valid.
/// </summary>
internal static class RunCommand
{
    public const string ApiUrls = $"{LoadProfile.Section}:ApiUrls";
    public const string HostUrls = $"{LoadProfile.Section}:HostUrls";
    public const string Server = $"{LoadProfile.Section}:Server";
    public const string Topology = $"{LoadProfile.Section}:Topology";
    public const string RunId = $"{LoadProfile.Section}:RunId";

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
        var server = settings.Optional(Server) ?? DefaultServer;
        if (server == Validity.ThrowAwayServer)
        {
            throw new ArgumentException($"{Server}={Validity.ThrowAwayServer} is for the tests that run the tool in their own process: a run from the command line is checked for durability (K108).");
        }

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
            server,
            settings.Optional(Topology) ?? DefaultTopology,
            settings.Optional(RunId));
        return (await RunOrchestrator.RunAsync(inputs, Console.Out, ct)).ExitCode;
    }

    /// <exception cref="ArgumentException">A part is not an absolute http address, or not a loopback one: the tokens of a run go there.</exception>
    internal static List<Uri> Urls(string text) => [.. Addresses.Split(text).Select(Parse)];

    private static Uri Parse(string part)
    {
        if (!Uri.TryCreate(part, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException($"'{part}' is not an absolute http address.");
        }

        // The host the request really goes to (Uri.Host), with no user info: "http://127.0.0.1:80@example.org" goes to example.org.
        return uri.UserInfo.Length == 0 && Loopback.IsHost(uri.Host)
            ? uri
            : throw new ArgumentException($"'{part}' is not a loopback address: a run sends its tokens to loopback nodes only.");
    }
}
