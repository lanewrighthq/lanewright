using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Engine.Runtime.Jobs;

/// <summary>
/// Runs the worker while the host runs (<see cref="JobExecutor.RunAsync"/>). Nothing escapes: a failure is logged,
/// and after <see cref="JobExecutorOptions.PollInterval"/> the worker starts again (F4).
/// </summary>
internal sealed class JobExecutorService(
    JobExecutor executor, TimeProvider time, IOptions<JobExecutorOptions> options, ILogger<JobExecutorService> logger)
    : BackgroundService
{
    private readonly JobExecutorOptions _options = options.Value;

    // The worker keeps its own pace, so its "round" is its whole run: it ends only by shutdown or a failure.
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => PollingLoop.RunAsync(
        async ct =>
        {
            await executor.RunAsync(ct);
            return false;
        },
        _options.PollInterval,
        time,
        failure => Log.JobRoundFailed(logger, failure),
        stoppingToken);
}
