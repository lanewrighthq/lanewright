using Engine.Core.Execution;

namespace Engine.Core.Tests.Harness;

/// <summary>Ids that count up, so a run is the same every time.</summary>
/// <param name="after">The ids start at the number after this one.</param>
public sealed class SequentialIds(int after = 0) : IIdGenerator
{
    private int _next = after;

    public Guid NewId() => new(++_next, 0, 0, new byte[8]);
}
