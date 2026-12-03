namespace Engine.Core.Execution;

/// <summary>Makes the ids of everything the executor creates: tokens, scopes, tasks, jobs, incidents.</summary>
public interface IIdGenerator
{
    Guid NewId();
}

/// <summary>Version 7 GUIDs, which sort by creation time and so keep database indexes compact.</summary>
public sealed class GuidV7IdGenerator(TimeProvider time) : IIdGenerator
{
    public Guid NewId() => Guid.CreateVersion7(time.GetUtcNow());
}
