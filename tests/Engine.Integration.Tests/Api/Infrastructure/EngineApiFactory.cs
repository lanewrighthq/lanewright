using Engine.Integration.Tests.Infrastructure;
using Engine.Persistence.Outbox;
using Engine.Runtime.History;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace Engine.Integration.Tests.Api.Infrastructure;

/// <summary>
/// The engine host on real Kestrel over a test database: <see cref="WebApplicationFactory{TEntryPoint}.CreateClient"/>
/// returns a client that goes over loopback HTTP, so body limits and path rules are the server's own (K84).
/// </summary>
public sealed class EngineApiFactory : WebApplicationFactory<Program>
{
    // A small pool: every test class has its own factory, and they run at the same time on one server (G8).
    private const string PoolSize = "8";

    private readonly TestDatabase _database;
    private readonly string _roles;
    private readonly IReadOnlyDictionary<string, string?> _settings;
    private readonly Action<IServiceCollection>? _services;

    /// <param name="database">The database the host runs on.</param>
    /// <param name="roles">The value of <c>Host:Roles</c>.</param>
    /// <param name="settings">Configuration values that come after the factory's own, so they can replace them.</param>
    /// <param name="services">Runs last, so it can replace the host's services.</param>
    public EngineApiFactory(
        TestDatabase database,
        string roles = "api",
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? services = null)
    {
        ArgumentNullException.ThrowIfNull(database);

        _database = database;
        _roles = roles;
        _settings = settings ?? new Dictionary<string, string?>();
        _services = services;
        UseKestrel(0);
    }

    /// <summary>Everything the host logged.</summary>
    public RecordingLoggerProvider Logs { get; } = new();

    /// <summary>Moves what the host wrote to the outbox into the history read model, once.</summary>
    public Task<DispatchResult> DispatchHistoryAsync(CancellationToken ct) =>
        Services.GetRequiredService<OutboxDispatcher>().DispatchOnceAsync(ct);

    /// <summary>
    /// The settings every test host starts with, whichever way it is built (the factory, or <c>EngineHostBuilder</c> on
    /// the test thread). A setting that comes after them replaces them.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, string?>> HostSettings(string connectionString, string roles) =>
    [
        new("Engine:ConnectionString", connectionString),
        new("Engine:MaxPoolSize", PoolSize),
        new("Host:Roles", roles),
        new("Auth:Authority", TestTokens.Issuer),
        new("Auth:Audience", TestTokens.Audience),

        // The host logs to a file (Q9) unless its path is empty: a test host writes none.
        new("LogFile:Path", string.Empty),

        // The Development settings of the host point at a local collector; a test host exports nothing.
        new("Telemetry:OtlpEndpoint", string.Empty),
    ];

    /// <summary>The settings as the command-line arguments of a real start.</summary>
    public static string[] ToArguments(IEnumerable<KeyValuePair<string, string?>> settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return [.. settings.Select(setting => $"--{setting.Key}={setting.Value}")];
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        // UseSetting, not ConfigureAppConfiguration: the factory hands these to Program as arguments, so the host reads
        // them before it builds (the roles decide what is registered).
        foreach (var (key, value) in HostSettings(_database.HostConnectionString, _roles).Concat(_settings))
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureLogging(logging => logging.ClearProviders().AddProvider(Logs));
        builder.ConfigureTestServices(services =>
        {
            // Configure, not PostConfigure: it must run before JwtBearer's own post-configure, which then uses this
            // configuration instead of fetching the issuer's metadata. The production code has no branch for tests.
            services.Configure<JwtBearerOptions>(
                JwtBearerDefaults.AuthenticationScheme,
                options =>
                {
                    var configuration = new OpenIdConnectConfiguration { Issuer = TestTokens.Issuer };
                    configuration.SigningKeys.Add(TestTokens.Key);
                    options.Configuration = configuration;
                });
            _services?.Invoke(services);
        });
    }
}
