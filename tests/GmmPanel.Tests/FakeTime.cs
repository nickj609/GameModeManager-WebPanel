namespace GmmPanel.Tests;

// A clock that only moves when a test moves it: Task.Delay(..., time) and the timers made from it fire in Advance, in the
// order they're due, so a test about a wait never depends on how busy the machine is
public sealed class FakeTime(DateTimeOffset? start = null) : TimeProvider
{
    private readonly object _lock = new();
    private readonly List<Timer> _timers = new();
    private DateTimeOffset _start = start ?? new(2026, 1, 5, 12, 0, 0, TimeSpan.Zero);
    private long _now;   // Ticks since _start

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() { lock (_lock) return _now; }
    public override DateTimeOffset GetUtcNow() { lock (_lock) return _start.AddTicks(_now); }

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new Timer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    // Moves the clock on, firing each timer that comes due on the way (outside the lock: a callback may set another)
    public void Advance(TimeSpan by)
    {
        long until;
        lock (_lock)
            until = _now + by.Ticks;
        while (true)
        {
            Timer? next;
            lock (_lock)
            {
                next = _timers.Where(t => t.Due <= until).OrderBy(t => t.Due).FirstOrDefault();
                if (next == null)
                {
                    _now = until;
                    return;
                }
                _now = Math.Max(_now, next.Due);
                if (next.Period > 0)
                    next.Due += next.Period;
                else
                    _timers.Remove(next);
            }
            next.Fire();
        }
    }

    // The clock on the wall put forward or back, with no time passing: timers and timestamps don't notice, as on a real machine
    public void SetClock(DateTimeOffset now) { lock (_lock) _start = now.AddTicks(-_now); }

    // Timers waiting now: a test can see that something is waiting before it moves the clock
    public int Waiting { get { lock (_lock) return _timers.Count; } }

    private sealed class Timer(FakeTime time, TimerCallback callback, object? state) : ITimer
    {
        public long Due { get; set; }
        public long Period { get; private set; }

        public void Fire() => callback(state);

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (time._lock)
            {
                time._timers.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan)
                    return true;
                Due = time._now + Math.Max(0, dueTime.Ticks);
                Period = period == Timeout.InfiniteTimeSpan ? 0 : period.Ticks;
                time._timers.Add(this);
            }
            return true;
        }

        public void Dispose()
        {
            lock (time._lock)
                time._timers.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}

// Tests that measure real time, or share something static, run on their own: never beside another class's tests
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AloneCollection
{
    public const string Name = "Alone";
}
