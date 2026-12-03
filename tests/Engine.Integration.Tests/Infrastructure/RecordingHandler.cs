using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Engine.Runtime.Jobs;

namespace Engine.Integration.Tests.Infrastructure;

/// <summary>A service task handler that records every call and does what the test tells it to.</summary>
public sealed class RecordingHandler : IServiceTaskHandler
{
    private readonly ConcurrentQueue<ServiceTaskContext> _calls = new();

    /// <summary>The calls so far, in order. A call is recorded before <see cref="Behavior"/> runs.</summary>
    public IReadOnlyList<ServiceTaskContext> Calls => [.. _calls];

    /// <summary>What a call does; by default it returns no variables.</summary>
    public Func<ServiceTaskContext, CancellationToken, Task<JsonObject?>> Behavior { get; set; } =
        (_, _) => Task.FromResult<JsonObject?>(null);

    public Task<JsonObject?> HandleAsync(ServiceTaskContext context, CancellationToken ct)
    {
        _calls.Enqueue(context);
        return Behavior(context, ct);
    }
}
