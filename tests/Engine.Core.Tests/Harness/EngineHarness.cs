using System.Text.Json.Nodes;
using Engine.Core.Execution;
using Engine.Core.Model;
using Engine.Core.Parsing;
using Engine.Expressions;
using Microsoft.Extensions.Time.Testing;

namespace Engine.Core.Tests.Harness;

/// <summary>
/// Runs one process instance in memory. It plays the runtime: it keeps the latest state, applies the effects
/// to its sets of open tasks, jobs and incidents, and drops the job a job or timer command consumed.
/// </summary>
public sealed class EngineHarness
{
    public static readonly Guid InstanceId = new("00000000-0000-0000-0000-0000000000aa");
    public static readonly DateTimeOffset StartTime = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly BpmnParser Parser = new(new ExpressionCompiler());

    private readonly ProcessExecutor _executor;
    private readonly List<EngineEffect> _allEffects = [];
    private readonly Dictionary<Guid, UserTaskCreated> _openTasks = [];
    private readonly Dictionary<Guid, JobScheduled> _openJobs = [];

    // When each open job was scheduled, so that timers due at the same moment fire in scheduling order.
    private readonly Dictionary<Guid, long> _jobSequence = [];
    private long _nextJobSequence;
    private readonly List<IncidentRaised> _openIncidents = [];
    private InstanceState? _state;
    private ExecutionResult? _last;

    private EngineHarness(ProcessDefinition definition)
    {
        Definition = definition;
        _executor = new ProcessExecutor(Time, new SequentialIds());
    }

    public ProcessDefinition Definition { get; }

    /// <summary>
    /// Whether the state is stored and read back through <see cref="InstanceStateSerializer"/> after every command
    /// that changed it, as the runtime does; on by default, so every test also guards the stored format.
    /// </summary>
    public bool RoundTripsState { get; set; } = true;

    public FakeTimeProvider Time { get; } = new(StartTime);

    public InstanceState State => _state ?? throw new InvalidOperationException("The instance has not started.");

    public ExecutionResult Last => _last ?? throw new InvalidOperationException("No command has run.");

    public IReadOnlyList<EngineEffect> AllEffects => _allEffects;

    /// <summary>The elements the tokens are on, sorted.</summary>
    public IReadOnlyList<string> ActiveElementIds =>
        [.. (_state?.Tokens ?? []).Select(token => token.ElementId).Order(StringComparer.Ordinal)];

    public IReadOnlyCollection<UserTaskCreated> OpenTasks => _openTasks.Values;

    public IReadOnlyCollection<JobScheduled> OpenJobs => _openJobs.Values;

    public IReadOnlyList<IncidentRaised> OpenIncidents => _openIncidents;

    public InstanceStatus Status => State.Status;

    /// <summary>Parses a document holding one process with this content.</summary>
    /// <exception cref="InvalidOperationException">The process cannot be deployed; the message lists why.</exception>
    public static EngineHarness FromProcessBody(string body) => FromXml(BpmnXml.Wrap(body));

    /// <exception cref="InvalidOperationException">The process cannot be deployed; the message lists why.</exception>
    public static EngineHarness FromFixture(string file) => FromXml(Fixtures.Read(file));

    public ExecutionResult Start(JsonObject? vars = null, string? startEventId = null) =>
        Execute(new StartInstance(InstanceId, null, vars, startEventId));

    public ExecutionResult CompleteTask(string elementId, JsonObject? vars = null, string by = "user") =>
        Execute(new CompleteUserTask(SingleOpenTask(elementId).TaskId, vars, by));

    public ExecutionResult CompleteJob(string elementId, JsonObject? vars = null) =>
        Execute(new CompleteJob(SingleOpenJob(elementId).JobId, vars));

    public ExecutionResult FailJob(string elementId, string msg = "boom") =>
        Execute(new FailJob(SingleOpenJob(elementId).JobId, msg));

    /// <summary>
    /// Moves the clock forward, firing each timer job that falls due on the way at its due time, earliest
    /// first, including those the firings schedule.
    /// </summary>
    public void Advance(TimeSpan by)
    {
        var until = Time.GetUtcNow() + by;
        while (_state?.Status == InstanceStatus.Active && NextDueTimer(until) is { } timer)
        {
            if (timer.DueAt > Time.GetUtcNow())
            {
                Time.SetUtcNow(timer.DueAt);
            }

            Execute(new FireTimer(timer.JobId));
        }

        Time.SetUtcNow(until);
    }

    public ExecutionResult RetryIncident(string elementId) =>
        Execute(new RetryIncident(Assert.Single(_openIncidents, incident => incident.ElementId == elementId).IncidentId));

    public ExecutionResult SetVariables(JsonObject v) => Execute(new SetVariables(v));

    public ExecutionResult Cancel() => Execute(new CancelInstance("cancelled by test"));

    /// <summary>Runs a command; if it throws, nothing here changes.</summary>
    /// <exception cref="InvalidOperationException">
    /// The engine scheduled or cancelled the job the command consumed (R15).
    /// </exception>
    public ExecutionResult Execute(EngineCommand cmd)
    {
        var result = _executor.Execute(Definition, _state, cmd);

        // The job the command names is consumed by the runtime, whatever the engine did with it.
        var consumedJob = cmd switch
        {
            CompleteJob complete => complete.JobId,
            FailJob fail => fail.JobId,
            FireTimer fire => fire.JobId,
            _ => (Guid?)null,
        };
        if (consumedJob is { } consumed && result.Effects.Any(effect => JobOf(effect) == consumed))
        {
            throw new InvalidOperationException($"The engine has effects on job {consumed}, which the command consumed.");
        }

        // A stale command returns the given state: the stored one is still current.
        _state = RoundTripsState && !ReferenceEquals(result.State, _state)
            ? InstanceStateSerializer.Deserialize(InstanceStateSerializer.Serialize(result.State))
            : result.State;
        _last = result;
        _allEffects.AddRange(result.Effects);
        foreach (var effect in result.Effects)
        {
            Apply(effect);
        }

        if (consumedJob is { } jobId)
        {
            RemoveJob(jobId);
        }

        return result;
    }

    public UserTaskCreated SingleOpenTask(string elementId) =>
        Assert.Single(_openTasks.Values, task => task.ElementId == elementId);

    private JobScheduled SingleOpenJob(string elementId) =>
        Assert.Single(_openJobs.Values, job => job.ElementId == elementId);

    private static EngineHarness FromXml(string xml)
    {
        var result = Parser.Parse(xml);
        return result.Definition is { } definition
            ? new EngineHarness(definition)
            : throw new InvalidOperationException(
                "The process cannot be deployed:" + string.Concat(result.Errors.Select(error => "\n  " + error)));
    }

    private JobScheduled? NextDueTimer(DateTimeOffset until) => _openJobs.Values
        .Where(job => job.Kind == JobKind.Timer && job.DueAt <= until)
        .OrderBy(job => job.DueAt)
        .ThenBy(job => _jobSequence[job.JobId])
        .FirstOrDefault();

    // An effect on something the harness does not know is an engine bug, so it fails loudly.
    private void Apply(EngineEffect effect)
    {
        switch (effect)
        {
            case UserTaskCreated created:
                _openTasks.Add(created.TaskId, created);
                break;
            case UserTaskCompleted completed:
                RemoveOpen(_openTasks, completed.TaskId, "task");
                break;
            case UserTaskCancelled cancelled:
                RemoveOpen(_openTasks, cancelled.TaskId, "task");
                break;
            case JobScheduled scheduled:
                _openJobs.Add(scheduled.JobId, scheduled);
                _jobSequence.Add(scheduled.JobId, _nextJobSequence++);
                break;
            case JobCancelled cancelled:
                if (!RemoveJob(cancelled.JobId))
                {
                    throw new InvalidOperationException($"No open job {cancelled.JobId} to remove.");
                }

                break;
            case IncidentRaised raised:
                _openIncidents.Add(raised);
                break;
            case IncidentResolved resolved:
                if (_openIncidents.RemoveAll(incident => incident.IncidentId == resolved.IncidentId) != 1)
                {
                    throw new InvalidOperationException($"No open incident {resolved.IncidentId} to resolve.");
                }

                break;
        }
    }

    private static Guid? JobOf(EngineEffect effect) => effect switch
    {
        JobScheduled scheduled => scheduled.JobId,
        JobCancelled cancelled => cancelled.JobId,
        _ => null,
    };

    private bool RemoveJob(Guid jobId) => _openJobs.Remove(jobId) & _jobSequence.Remove(jobId);

    private static void RemoveOpen<T>(Dictionary<Guid, T> open, Guid id, string what)
    {
        if (!open.Remove(id))
        {
            throw new InvalidOperationException($"No open {what} {id} to remove.");
        }
    }
}
