namespace Engine.Runtime.Jobs;

public sealed class JobExecutorOptions
{
    /// <summary>The name of this worker in the leases it takes; by default the machine name and a new GUID.</summary>
    public string? WorkerId { get; set; }

    /// <summary>The most jobs one round takes.</summary>
    public int BatchSize { get; set; } = 32;

    /// <summary>The most service jobs that run at the same time.</summary>
    public int MaxConcurrency { get; set; } = 16;

    /// <summary>
    /// The most timer and timer-start jobs that run at the same time. They have slots of their own, which service
    /// handlers never hold (P17).
    /// </summary>
    public int TimerConcurrency { get; set; } = 4;

    /// <summary>The wait after a round that found fewer than <see cref="BatchSize"/> jobs.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromMilliseconds(500);

    /// <summary>How long a taken job stays with this worker before another one may take it.</summary>
    public TimeSpan LeaseDuration { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>The longest a handler may run. It must be shorter than <see cref="LeaseDuration"/>.</summary>
    public TimeSpan HandlerTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// How long shutdown waits for a handler it has asked to stop. One that ends inside it gives its job back at once;
    /// one still running keeps the lease, which runs out on its own, so that no second worker runs the job beside it.
    /// It must be shorter than <see cref="HandlerTimeout"/>.
    /// </summary>
    public TimeSpan ShutdownGrace { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>The wait after the first failed attempt; it doubles with each further one, up to <see cref="RetryBackoffMax"/>.</summary>
    public TimeSpan RetryBackoffBase { get; set; } = TimeSpan.FromSeconds(10);

    public TimeSpan RetryBackoffMax { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>These options, if every one is in range.</summary>
    /// <exception cref="ArgumentException">An option is out of range; the message names it.</exception>
    internal JobExecutorOptions Validated()
    {
        Require(BatchSize >= 1, $"BatchSize must be at least 1, not {BatchSize}.");
        Require(MaxConcurrency >= 1, $"MaxConcurrency must be at least 1, not {MaxConcurrency}.");
        Require(TimerConcurrency >= 1, $"TimerConcurrency must be at least 1, not {TimerConcurrency}.");
        Require(OptionChecks.IsDelay(PollInterval), $"PollInterval must be a positive delay, not {PollInterval}.");
        Require(HandlerTimeout > TimeSpan.Zero, $"HandlerTimeout must be positive, not {HandlerTimeout}.");
        Require(
            HandlerTimeout < LeaseDuration,
            $"The handler timeout ({HandlerTimeout}) must be shorter than the lease ({LeaseDuration}), "
            + "or a job would be taken by a second worker while its handler still runs.");
        Require(
            ShutdownGrace >= TimeSpan.Zero && ShutdownGrace < HandlerTimeout,
            $"ShutdownGrace ({ShutdownGrace}) must be at least zero and shorter than the handler timeout ({HandlerTimeout}).");
        Require(RetryBackoffBase > TimeSpan.Zero, $"RetryBackoffBase must be positive, not {RetryBackoffBase}.");
        Require(
            RetryBackoffMax >= RetryBackoffBase,
            $"RetryBackoffMax ({RetryBackoffMax}) must not be below RetryBackoffBase ({RetryBackoffBase}).");
        return this;

        static void Require(bool valid, string problem) => OptionChecks.Require(valid, "job executor", problem);
    }
}
