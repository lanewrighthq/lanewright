namespace Engine.Integration.Tests.Infrastructure;

/// <summary>
/// A clock that records the length of each wait asked of it and ends the wait at once. Its timestamp moves only
/// when told to. For tests of how long a loop waits.
/// </summary>
public sealed class RecordingTimeProvider : TimeProvider
{
    private readonly Lock _gate = new();
    private readonly List<double> _waits = [];
    private readonly List<(Func<IReadOnlyList<double>, bool> Condition, TaskCompletionSource Reached)> _watchers = [];
    private long _timestamp;

    /// <summary>The waits so far, in seconds.</summary>
    public IReadOnlyList<double> Waits
    {
        get
        {
            lock (_gate)
            {
                return [.. _waits];
            }
        }
    }

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => Interlocked.Read(ref _timestamp);

    public void Elapse(TimeSpan by) => Interlocked.Add(ref _timestamp, by.Ticks);

    /// <summary>Completes once at least <paramref name="count"/> waits have been asked for.</summary>
    public Task UntilWaitsAsync(int count) => UntilAsync(waits => waits.Count >= count);

    /// <summary>Completes once the waits asked for so far meet the condition.</summary>
    public Task UntilAsync(Func<IReadOnlyList<double>, bool> condition)
    {
        lock (_gate)
        {
            if (condition(_waits))
            {
                return Task.CompletedTask;
            }

            var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _watchers.Add((condition, reached));
            return reached.Task;
        }
    }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        lock (_gate)
        {
            _waits.Add(dueTime.TotalSeconds);
            foreach (var watcher in _watchers.Where(watcher => watcher.Condition(_waits)).ToList())
            {
                watcher.Reached.TrySetResult();
                _watchers.Remove(watcher);
            }
        }

        return System.CreateTimer(callback, state, TimeSpan.Zero, period);
    }
}
