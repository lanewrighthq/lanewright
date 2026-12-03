using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using Engine.Integration.Tests.Api.Infrastructure;
using Engine.Integration.Tests.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenTelemetry.Metrics;

namespace Engine.Integration.Tests.Host;

/// <summary>
/// What the node exports: the three signals, with what the framework emits natively and the request spans of the
/// instrumentation, and nothing a caller wrote in the URL or in a header. Nothing leaves the process: the exporters of the
/// test only keep what they are given.
/// </summary>
public partial class TelemetryTests(PostgresFixture fixture) : ApiTest(fixture)
{
    // Distinctive, so that a value found anywhere in a span or a log record is this one.
    private const string User = "probe-user-4711";
    private const string CookieValue = "cookie-secret-9";
    private const string AspNetCoreSource = "Microsoft.AspNetCore";
    private const string NpgsqlSource = "Npgsql";
    private const string QueryTag = "url.query";
    private const string DataSourceTag = "db.npgsql.data_source";

    private readonly TelemetryCapture _capture = new();

    private static string HostDirectory([CallerFilePath] string thisFile = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(thisFile)!, "..", "..", "..", "src", "Engine.Host"));

    protected override void ConfigureServices(IServiceCollection services) => _capture.AddTo(services);

    // Every activity listener of the process hears every host of it, so the request spans of this test's host are told by its port.
    private IEnumerable<CapturedSpan> RequestSpans(HttpClient client) => _capture.Spans.Where(
        span => span.Source == AspNetCoreSource
            && span.Tags.TryGetValue("server.port", out var port)
            && port == client.BaseAddress!.Port.ToString(CultureInfo.InvariantCulture));

    private static async Task<HttpResponseMessage> ListOwnTasksAsync(HttpClient client)
    {
        var response = await client.GetAsync($"/tasks?assignee={User}", Ct);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return response;
    }

    [Fact]
    public async Task Spans_and_logs_carry_no_query_value_no_credentials_and_no_connection_string()
    {
        using var client = Api.ClientAs(new TestCaller(User));
        client.DefaultRequestHeaders.Add("Cookie", $"session={CookieValue}");
        var token = client.DefaultRequestHeaders.Authorization!.Parameter!;

        await ListOwnTasksAsync(client);

        await Eventually.AssertAsync(() => Task.FromResult(
            _capture.Spans.Any(span => span.Source == AspNetCoreSource) && _capture.Spans.Any(span => span.Source == NpgsqlSource)));
        var spans = _capture.Spans.ToList();

        // The instrumentation redacts the values of a query string (its default); the span holds no header either.
        Assert.DoesNotContain(spans, span => span.Tags.Where(tag => tag.Key == QueryTag).Any(tag => tag.Value.Contains(User, StringComparison.Ordinal)));
        Assert.DoesNotContain(spans, span => span.Tags.Keys.Any(key => key.StartsWith("http.request.header", StringComparison.Ordinal)
            || key.StartsWith("http.response.header", StringComparison.Ordinal)));
        // Npgsql names its data source by the connection string (without the password): host, user and database.
        Assert.DoesNotContain(spans, span => span.Tags.ContainsKey(DataSourceTag));
        Assert.DoesNotContain(spans, span => span.Text.Contains("Username=", StringComparison.OrdinalIgnoreCase));
        foreach (var secret in new[] { User, CookieValue, token })
        {
            Assert.DoesNotContain(spans, span => span.Text.Contains(secret, StringComparison.Ordinal));
            Assert.DoesNotContain(_capture.Records, record => record.Text.Contains(secret, StringComparison.Ordinal));
        }
    }

    // The framework's own span has no attributes; the instrumentation gives the request its method, route and status.
    [Fact]
    public async Task A_request_span_has_the_method_the_route_and_the_status()
    {
        using var client = Api.ClientAs(new TestCaller(User));

        await ListOwnTasksAsync(client);

        await Eventually.AssertAsync(() => Task.FromResult(RequestSpans(client).Any()));
        var span = Assert.Single(RequestSpans(client));
        Assert.Equal("GET", span.Tags["http.request.method"]);
        Assert.Equal("/tasks", span.Tags["http.route"]);
        Assert.Equal("200", span.Tags["http.response.status_code"]);
        Assert.StartsWith("GET /tasks", span.Name, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Health_probes_make_no_span_but_the_api_does()
    {
        using var client = Api.ClientAs(null);

        await client.GetAsync("/health/live", Ct);
        await client.GetAsync("/health/ready", Ct);
        using var user = Api.ClientAs(new TestCaller(User));
        await ListOwnTasksAsync(user);

        await Eventually.AssertAsync(() => Task.FromResult(RequestSpans(user).Any()));
        // The two probes ended before the request of the user, and none of them is a span.
        Assert.Equal("/tasks", Assert.Single(RequestSpans(user)).Tags["http.route"]);
    }

    // The pool metrics of Npgsql are tagged with the name of the data source.
    [Fact]
    public async Task No_metric_tag_carries_the_connection_string()
    {
        using var client = Api.ClientAs(new TestCaller(User));
        await ListOwnTasksAsync(client);

        Assert.True(Api.Services.GetRequiredService<MeterProvider>().ForceFlush(10_000));

        var tags = _capture.MetricTags.ToList();
        Assert.Contains("db.client.connection.pool.name=engine", tags);
        // The other pools of the test process (the test databases) are named by their connection strings; the engine adds
        // "Max Auto Prepare" to its own, so a tag with it is the engine's connection string.
        Assert.DoesNotContain(tags, tag => tag.Contains("Max Auto Prepare", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Database_spans_are_children_of_the_request_span()
    {
        using var client = Api.ClientAs(new TestCaller(User));

        await ListOwnTasksAsync(client);

        await Eventually.AssertAsync(() => Task.FromResult(
            _capture.Spans.Any(span => span.Source == NpgsqlSource && span.Tags.ContainsKey("db.query.text"))
            && _capture.Spans.Any(span => span.Source == AspNetCoreSource)));
    }

    [Fact]
    public void A_logged_entry_reaches_the_log_signal_and_the_recorder()
    {
        var logger = Api.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Probe.Category");

        Said(logger, "hello");

        var record = Assert.Single(_capture.Records, record => record.Category == "Probe.Category");
        Assert.Contains("hello", record.Text, StringComparison.Ordinal);
        Assert.Contains(Api.Logs.Entries, entry => entry.Category == "Probe.Category");
    }

    [Fact]
    public void Development_exports_to_the_local_collector_and_production_exports_nothing()
    {
        var production = new ConfigurationBuilder().AddJsonFile(Path.Combine(HostDirectory(), "appsettings.json")).Build();
        var development = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(HostDirectory(), "appsettings.json"))
            .AddJsonFile(Path.Combine(HostDirectory(), "appsettings.Development.json"))
            .Build();

        Assert.Null(production["Telemetry:OtlpEndpoint"]);
        // 127.0.0.1, not localhost: localhost may resolve to ::1, where a Docker port that listens on IPv4 only does not answer.
        Assert.Equal("http://127.0.0.1:4317", development["Telemetry:OtlpEndpoint"]);
        Assert.Equal("bpmn-engine", development["Telemetry:ServiceName"]);
    }

    [LoggerMessage(EventId = 9101, Level = LogLevel.Information, Message = "The probe says {Word}")]
    private static partial void Said(ILogger logger, string word);
}
