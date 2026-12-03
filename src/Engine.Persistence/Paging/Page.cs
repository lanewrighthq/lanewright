namespace Engine.Persistence.Paging;

/// <summary>The place of a task or an incident in its list: when it was created, then its id.</summary>
public readonly record struct TimeKey(DateTimeOffset At, Guid Id);

/// <summary>The place of an event in an instance's history: the version of its command, then its ordinal.</summary>
public readonly record struct HistoryKey(long InstanceVersion, int Ordinal);

/// <summary>One page of a list read by keyset.</summary>
/// <param name="Items">At most the limit that was asked for.</param>
/// <param name="HasMore">Whether the list goes on after the last item.</param>
public sealed record Page<T>(IReadOnlyList<T> Items, bool HasMore);
