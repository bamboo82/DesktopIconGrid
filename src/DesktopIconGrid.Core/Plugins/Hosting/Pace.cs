namespace DesktopIconGrid.Core.Plugins.Hosting;

/// <summary>
/// Lets through at most <see cref="PerSecond"/> of something a second for each tile; of those that come quicker the last one
/// follows when its time has come, so what is seen in the end is what was sent last. In the host, so that a plugin that shows
/// too often costs no pipe, and again in the bar, which does not trust the host to do it.
/// </summary>
internal sealed class Pace<T>(TimeProvider time, Action<Guid, T> pass) : IDisposable
{
    public const int PerSecond = 4;

    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(1.0 / PerSecond);

    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, Entry> _entries = [];

    public void Offer(Guid tile, T value)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(tile, out var entry))
            {
                _entries[tile] = entry = new Entry();
            }

            entry.Waiting = value;
            entry.IsWaiting = true;
            if (entry.Timer is not null)
            {
                return; // it goes when the timer does
            }

            var left = entry.Passed is { } passed ? Gap - time.GetElapsedTime(passed) : TimeSpan.Zero;
            if (left <= TimeSpan.Zero)
            {
                Pass(tile, entry);
            }
            else
            {
                entry.Timer = time.CreateTimer(_ => Due(tile, entry), null, left, Timeout.InfiniteTimeSpan);
            }
        }
    }

    /// <summary>The tile is gone: what waits for it goes nowhere.</summary>
    public void Forget(Guid tile)
    {
        lock (_gate)
        {
            if (_entries.Remove(tile, out var entry))
            {
                entry.Timer?.Dispose();
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var entry in _entries.Values)
            {
                entry.Timer?.Dispose();
            }

            _entries.Clear();
        }
    }

    private void Due(Guid tile, Entry entry)
    {
        lock (_gate)
        {
            if (_entries.GetValueOrDefault(tile) != entry)
            {
                return;
            }

            entry.Timer?.Dispose();
            entry.Timer = null;
            if (entry.IsWaiting)
            {
                Pass(tile, entry);
            }
        }
    }

    /// <summary>Within the lock, so that two never change places.</summary>
    private void Pass(Guid tile, Entry entry)
    {
        var value = entry.Waiting!;
        entry.Waiting = default;
        entry.IsWaiting = false;
        entry.Passed = time.GetTimestamp();
        pass(tile, value);
    }

    private sealed class Entry
    {
        public T? Waiting;
        public bool IsWaiting;
        public long? Passed;
        public ITimer? Timer;
    }
}

/// <summary>At most so many of something in a time; the others are refused.</summary>
internal sealed class Quota(TimeProvider time, int most, TimeSpan window)
{
    private readonly Lock _gate = new();
    private readonly Queue<long> _taken = [];

    public bool Take()
    {
        lock (_gate)
        {
            while (_taken.TryPeek(out var first) && time.GetElapsedTime(first) >= window)
            {
                _taken.Dequeue();
            }

            if (_taken.Count >= most)
            {
                return false;
            }

            _taken.Enqueue(time.GetTimestamp());
            return true;
        }
    }
}
