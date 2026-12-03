namespace Engine.Runtime.Health;

/// <summary>The waits at which the lag health checks complain (K41).</summary>
public sealed class HealthOptions
{
    /// <summary>How long the oldest due job nobody holds may wait before the job check is degraded.</summary>
    public TimeSpan JobLagDegraded { get; set; } = TimeSpan.FromSeconds(10);

    public TimeSpan JobLagUnhealthy { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How long the oldest history in the outbox may wait before the outbox check is degraded.</summary>
    public TimeSpan OutboxLagDegraded { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan OutboxLagUnhealthy { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>These options, if every one is in range.</summary>
    /// <exception cref="ArgumentException">An option is out of range; the message names it.</exception>
    internal HealthOptions Validated()
    {
        const string owner = "health";
        OptionChecks.Require(
            JobLagDegraded > TimeSpan.Zero && JobLagUnhealthy >= JobLagDegraded,
            owner,
            $"JobLagDegraded ({JobLagDegraded}) must be positive and not above JobLagUnhealthy ({JobLagUnhealthy}).");
        OptionChecks.Require(
            OutboxLagDegraded > TimeSpan.Zero && OutboxLagUnhealthy >= OutboxLagDegraded,
            owner,
            $"OutboxLagDegraded ({OutboxLagDegraded}) must be positive and not above OutboxLagUnhealthy ({OutboxLagUnhealthy}).");
        return this;
    }
}
