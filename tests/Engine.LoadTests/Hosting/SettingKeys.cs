using Engine.Api.Auth;
using Engine.Host;
using Engine.LoadTests.Profiles;
using Engine.Runtime.Hosting;

namespace Engine.LoadTests.Hosting;

/// <summary>
/// The configuration keys of the engine's host that the tool sets or reads, written once. Each is built from the engine's own
/// section constant and property names where they exist; the section of <see cref="EngineOptions"/> is private to the host, so
/// <c>SettingKeysTests</c> binds every key to the real options.
/// </summary>
internal static class SettingKeys
{
    private const string EngineSection = "Engine";

    public const string ConnectionString = $"{EngineSection}:{nameof(EngineOptions.ConnectionString)}";
    public const string MaxPoolSize = $"{EngineSection}:{nameof(EngineOptions.MaxPoolSize)}";
    public const string RolesKey = $"{EngineHostOptions.Section}:{nameof(EngineHostOptions.Roles)}";
    public const string AuthAuthority = $"{AuthOptions.Section}:{nameof(AuthOptions.Authority)}";
    public const string AuthAudience = $"{AuthOptions.Section}:{nameof(AuthOptions.Audience)}";
    public const string LogFilePath = $"{LogFileOptions.Section}:{nameof(LogFileOptions.Path)}";
    public const string OtlpEndpoint = $"{TelemetryOptions.Section}:{nameof(TelemetryOptions.OtlpEndpoint)}";

    // The load host's own keys.
    public const string TraceSampleRatio = $"{LoadProfile.Section}:TraceSampleRatio";

    // Framework keys.
    public const string Urls = "urls";
    public const string DefaultLogLevel = "Logging:LogLevel:Default";

    /// <summary>The value of <see cref="HostRoles"/> for a node that runs the loops and no API.</summary>
    public static readonly string WorkerRole = nameof(HostRoles.Worker).ToLowerInvariant();

    /// <summary>The setting as a command-line argument.</summary>
    public static string Argument(string key, string value) => $"--{key}={value}";
}
