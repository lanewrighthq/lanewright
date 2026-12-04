namespace Engine.LoadTests.Workloads;

/// <summary>
/// The tasks the feed handed out lately. A task stays in the lists until its command is done, so the feed must not hand it out again
/// while it is queued or running; after that it is gone from the lists and nothing needs remembering. Two generations of a fixed size
/// bound the memory of the generator (the one process whose lag is judged) however long the run is: a task is remembered for at least
/// one and at most two generations of hand-outs.
/// </summary>
internal sealed class HandedSet(int generationSize)
{
    private readonly object _gate = new();
    private HashSet<Guid> _current = [];
    private HashSet<Guid> _previous = [];

    /// <returns><c>true</c> when the task was not handed out lately; it then counts as handed out.</returns>
    public bool TryAdd(Guid taskId)
    {
        lock (_gate)
        {
            if (_current.Contains(taskId) || _previous.Contains(taskId))
            {
                return false;
            }

            _current.Add(taskId);
            if (_current.Count >= generationSize)
            {
                _previous = _current;
                _current = [];
            }

            return true;
        }
    }

    /// <summary>Forgets a task that was not handed out after all (its queue was full).</summary>
    public void Forget(Guid taskId)
    {
        lock (_gate)
        {
            _current.Remove(taskId);
            _previous.Remove(taskId);
        }
    }

    /// <summary>How many tasks are remembered now; never more than twice the generation size.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _current.Count + _previous.Count;
            }
        }
    }
}
