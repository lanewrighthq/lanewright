using System.Net.Sockets;
using System.Text.Json;

namespace Engine.Integration.Tests.Infrastructure;

/// <summary>
/// The Docker client of Testcontainers asks for <see cref="ClientDefault"/>, which an older daemon refuses.
/// This asks the daemon for its version and, if it is older, requests that one through the variable
/// Testcontainers reads. It must run before the first use of Testcontainers.
/// <para>
/// The daemon is found only through <c>DOCKER_HOST</c> and the two default socket paths. Testcontainers has
/// other ways: when <c>~/.testcontainers.properties</c> sets <c>docker.host</c>, or <c>DOCKER_CONTEXT</c> is
/// set, nothing is negotiated, because the daemon asked here could be another one. A current context chosen
/// with <c>docker context use</c> is not looked at.
/// </para>
/// </summary>
internal static class DockerApiVersion
{
    private const string Variable = "DOCKER_API_VERSION";
    private const string UnixScheme = "unix://";

    private static readonly Version ClientDefault = new(1, 44);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Sets the variable for this process only. A value that is already set stays, and after any failure it
    /// stays unset, so that Testcontainers reports its own error; the failure is written to the error output.
    /// </summary>
    public static async Task NegotiateAsync(CancellationToken ct)
    {
        if (Environment.GetEnvironmentVariable(Variable) is not null)
        {
            return;
        }

        try
        {
            if (!IsDaemonChosenElsewhere()
                && SocketPath() is { } socket
                && VersionToRequest(await QueryDaemonAsync(socket, ct)) is { } version)
            {
                Environment.SetEnvironmentVariable(Variable, version);
            }
        }
        catch (Exception exception) when (!ct.IsCancellationRequested)
        {
            // Best effort: Testcontainers meets the daemon next and reports its own error. This says why
            // that error may be about the API version although it was to be negotiated.
            await Console.Error.WriteLineAsync($"The Docker API version was not negotiated: {exception}");
        }
    }

    /// <returns>Whether a line of a Testcontainers properties file gives <c>docker.host</c> a value.</returns>
    public static bool SetsDockerHost(IEnumerable<string> propertyLines) => propertyLines.Any(line =>
        line.Split('=', 2) is [var key, var value] && key.Trim() == "docker.host" && value.Trim().Length > 0);

    // Testcontainers would then talk to a daemon that SocketPath may not find.
    private static bool IsDaemonChosenElsewhere()
    {
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DOCKER_CONTEXT")))
        {
            return true;
        }

        var properties = Path.Combine(Home, ".testcontainers.properties");
        return File.Exists(properties) && SetsDockerHost(File.ReadLines(properties));
    }

    private static string Home => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    /// <returns>
    /// The version to request: the daemon's own, if it is older than the client's default; otherwise
    /// <c>null</c>, also for a text that is not a version.
    /// </returns>
    public static string? VersionToRequest(string? daemonApiVersion) =>
        Version.TryParse(daemonApiVersion, out var version) && version < ClientDefault ? daemonApiVersion : null;

    // Where Testcontainers looks. Only a unix socket can be asked here.
    private static string? SocketPath()
    {
        if (Environment.GetEnvironmentVariable("DOCKER_HOST") is { Length: > 0 } host)
        {
            return host.StartsWith(UnixScheme, StringComparison.Ordinal) ? host[UnixScheme.Length..] : null;
        }

        string[] candidates = [Path.Combine(Home, ".docker", "run", "docker.sock"), "/var/run/docker.sock"];
        return Array.Find(candidates, File.Exists);
    }

    private static async Task<string?> QueryDaemonAsync(string socketPath, CancellationToken ct)
    {
        using var handler = new SocketsHttpHandler
        {
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                try
                {
                    await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
        using var client = new HttpClient(handler) { Timeout = Timeout };

        // The host name is not used: the callback decides where to connect. The path has no version, which
        // every daemon accepts.
        using var body = JsonDocument.Parse(await client.GetStringAsync(new Uri("http://localhost/version"), ct));
        return body.RootElement.GetProperty("ApiVersion").GetString();
    }
}
