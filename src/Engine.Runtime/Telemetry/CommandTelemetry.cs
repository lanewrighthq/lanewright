using System.Diagnostics;
using Engine.Core.Execution;
using Engine.Runtime.Commands;

namespace Engine.Runtime.Telemetry;

/// <summary>The metrics and the activity of one command, recorded when it is disposed.</summary>
internal sealed class CommandTelemetry : IDisposable
{
    private readonly EngineMetrics _metrics;
    private readonly string _command;
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly Activity? _activity;

    // Until the command says otherwise it has failed.
    private string _outcome = "failed";

    public CommandTelemetry(EngineMetrics metrics, string tenantId, string command)
    {
        _metrics = metrics;
        _command = command;
        _activity = EngineTelemetry.ActivitySource.StartActivity("engine.command");
        _activity?.SetTag("engine.tenant", tenantId);
        _activity?.SetTag("engine.command", command);
    }

    public void SetInstance(Guid instanceId) => _activity?.SetTag("engine.instance_id", instanceId.ToString());

    public void SetAttempts(int attempts) => _activity?.SetTag("engine.attempts", attempts);

    public void Succeeded(CommandOutcome outcome) => _outcome = outcome switch
    {
        CommandOutcome.Applied => "applied",
        CommandOutcome.Duplicate => "duplicate",

        // A late job or timer, or one another worker holds now: nothing changed, and that is no error.
        _ => "unchanged",
    };

    /// <summary>
    /// A refusal by the engine or the core is <c>rejected</c>; a command its caller gave up on (a request aborted, a
    /// host stopping) is <c>cancelled</c> and no error (M8); any other exception is <c>failed</c>.
    /// </summary>
    public void Failed(Exception failure)
    {
        if (failure is OperationCanceledException)
        {
            _outcome = "cancelled";
            return;
        }

        _outcome = failure is ExecutionException or EngineException ? "rejected" : "failed";
        // The type only: messages can carry the caller's data.
        _activity?.SetStatus(ActivityStatusCode.Error, failure.GetType().Name);
    }

    public void Dispose()
    {
        _metrics.CommandEnded(_command, _outcome, Stopwatch.GetElapsedTime(_started));
        _activity?.SetTag("engine.outcome", _outcome);
        _activity?.Dispose();
    }
}
