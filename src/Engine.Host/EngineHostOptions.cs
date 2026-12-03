using Engine.Runtime;
using Engine.Runtime.Jobs;

namespace Engine.Host;

/// <summary>Which roles the node takes and how long it has to stop (K54, K56).</summary>
internal sealed class EngineHostOptions
{
    public const string Section = "Host";

    /// <summary>How much longer than the job executor's shutdown grace the host waits for the rest of its shutdown.</summary>
    public static readonly TimeSpan ShutdownMargin = TimeSpan.FromSeconds(5);

    private const string RolesKey = Section + ":Roles";
    private const string ApiRole = "api";
    private const string WorkerRole = "worker";

    /// <summary>The roles, comma-separated: <c>api</c>, <c>worker</c>, or both.</summary>
    public string? Roles { get; set; } = $"{ApiRole},{WorkerRole}";

    /// <summary>
    /// How long the host waits for its services to stop. It leaves room for the job executor's handlers to end
    /// (<see cref="JobExecutorOptions.ShutdownGrace"/>), for Kestrel to drain the requests in flight, and for the last
    /// commits.
    /// </summary>
    public TimeSpan ShutdownTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The roles of <see cref="Roles"/>: comma-separated, trimmed, case-insensitive; one may be named twice.</summary>
    /// <exception cref="ArgumentException">Empty, or a name other than api / worker; the message names Host:Roles.</exception>
    public HostRoles ParseRoles()
    {
        var roles = HostRoles.None;
        foreach (var name in (Roles ?? string.Empty).Split(','))
        {
            roles |= name.Trim().ToLowerInvariant() switch
            {
                ApiRole => HostRoles.Api,
                WorkerRole => HostRoles.Worker,
                _ => throw new ArgumentException(
                    $"Invalid roles in {RolesKey}: '{Roles}' must be a comma-separated list of '{ApiRole}' and '{WorkerRole}'."),
            };
        }

        return roles;
    }

    /// <summary>These options, if every one is in range on its own.</summary>
    /// <exception cref="ArgumentException">An option is out of range; the message names it.</exception>
    internal EngineHostOptions Validated()
    {
        ParseRoles();
        OptionChecks.Require(ShutdownTimeout > TimeSpan.Zero, "host", $"ShutdownTimeout ({ShutdownTimeout}) must be positive.");
        return this;
    }

    /// <summary>Whether the timeout leaves room for the executor's grace and the rest of the shutdown.</summary>
    internal bool CoversShutdownOf(JobExecutorOptions jobs) => ShutdownTimeout >= jobs.ShutdownGrace + ShutdownMargin;
}
