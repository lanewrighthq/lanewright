using System.Net.Http.Json;
using System.Text.Json;
using Engine.LoadTests.Hosting;

namespace Engine.LoadTests.Client;

/// <summary>Reads and resets the metrics of the load nodes through their two loopback routes.</summary>
internal sealed class HostMetricsClient : IDisposable
{
    /// <summary>How long one node may take to answer.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);
    private static readonly JsonSerializerOptions Web = ToolJson.Web;

    private readonly HttpClient _http = new(new SocketsHttpHandler { UseProxy = false, UseCookies = false }, disposeHandler: true) { Timeout = Timeout };
    private readonly IReadOnlyList<Uri> _hosts;

    public HostMetricsClient(IReadOnlyList<Uri> hosts) => _hosts = hosts;

    public int Count => _hosts.Count;

    public void Dispose() => _http.Dispose();

    /// <exception cref="HttpRequestException">A node did not answer, or refused.</exception>
    public async Task ResetAsync(CancellationToken ct)
    {
        foreach (var host in _hosts)
        {
            using var response = await _http.PostAsync(Url(host, LoadHost.MetricsResetPath), content: null, ct);
            response.EnsureSuccessStatusCode();
        }
    }

    /// <exception cref="HttpRequestException">A node did not answer, or refused.</exception>
    public async Task<IReadOnlyList<MetricsSnapshot>> SnapshotsAsync(CancellationToken ct)
    {
        var snapshots = new List<MetricsSnapshot>(_hosts.Count);
        foreach (var host in _hosts)
        {
            snapshots.Add(await _http.GetFromJsonAsync<MetricsSnapshot>(Url(host, LoadHost.MetricsPath), Web, ct)
                ?? throw new HttpRequestException("A node answered with an empty metrics document."));
        }

        return snapshots;
    }

    private static string Url(Uri host, string path) => host.GetLeftPart(UriPartial.Authority) + path;
}
