using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Engine.LoadTests.Hosting;

/// <summary>
/// What a node runs with, as its metrics route reports it: the database it is on, its roles, its service-task handler and its trace
/// sampling. A run compares it with what it is about to measure (review I3); the result keeps it with the node's numbers.
/// </summary>
/// <param name="Database">The name of the database only: never the connection string.</param>
/// <param name="Roles">The node's <c>Host:Roles</c>; empty when it was not set (the host then takes both roles).</param>
/// <param name="TraceSampleRatio">The ratio of the telemetry scenario; <c>null</c> when the host samples as it does by default.</param>
internal sealed record NodeInfo(
    string Database, string Roles, LoadHandlerMode HandlerMode, TimeSpan HandlerDelay, IReadOnlyList<string> HandlerTenants, double? TraceSampleRatio)
{
    /// <summary>Whether the node runs the job loops, and so the service-task handler.</summary>
    public bool RunsJobs => Roles.Length == 0 || Roles.Contains(SettingKeys.WorkerRole, StringComparison.OrdinalIgnoreCase);

    /// <summary>What a node built with this configuration runs with.</summary>
    public static NodeInfo From(IConfiguration configuration, LoadHandlerOptions handler)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(handler);

        return new NodeInfo(
            new NpgsqlConnectionStringBuilder(configuration[SettingKeys.ConnectionString]).Database ?? string.Empty,
            configuration[SettingKeys.RolesKey] ?? string.Empty,
            handler.Mode,
            handler.Delay,
            handler.Tenants,
            TraceSampleRatioOf(configuration));
    }

    /// <summary>The trace sample ratio the configuration sets, or <c>null</c>.</summary>
    public static double? TraceSampleRatioOf(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        return double.TryParse(
            configuration[SettingKeys.TraceSampleRatio], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ratio)
            ? ratio
            : null;
    }
}
