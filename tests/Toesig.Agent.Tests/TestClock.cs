using System.Diagnostics;

namespace Toesig.Agent.Tests;

/// <summary>
/// A clock the test moves by hand, for what the agent times through <see cref="TimeProvider"/> (ADR-0080). Nothing the agent times
/// happens until the test moves the clock, and then each timer fires at its own moment, earliest first. The only real waiting is for
/// the agent's own threads to set the timer the test expects, so a test says exactly when a beat is due and never sleeps to find out,
/// and a runner too busy to keep real time cannot make it flaky.
/// </summary>
internal sealed class TestClock : TimeProvider
{
    private static readonly DateTimeOffset _start = new(2026, 12, 2, 10, 0, 0, TimeSpan.Zero);
    private readonly Lock _gate = new();
    private readonly List<ClockTimer> _timers = [];
    // How many times a timer has been set for each moment, counting those since fired or disposed: two timers can fall on one moment,
    // as the upgrade's deadline and the greeting's do when the upgrade takes no time on this clock.
    private readonly Dictionary<long, int> _settings = [];
    private long _now;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <summary>How far the test has moved the clock.</summary>
    public TimeSpan Now
    {
        get
        {
            lock (_gate)
            {
                return TimeSpan.FromTicks(_now);
            }
        }
    }

    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _now;
        }
    }

    public override DateTimeOffset GetUtcNow() => _start + Now;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = new ClockTimer(this, callback, state);
        timer.Change(dueTime, period);
        return timer;
    }

    /// <summary>Whether a timer is set for exactly <paramref name="at"/> on this clock.</summary>
    public bool Waiting(TimeSpan at)
    {
        lock (_gate)
        {
            return _timers.Exists(timer => timer.Due == at.Ticks);
        }
    }

    /// <summary>Waits in real time, ten seconds at most, for something to set a timer for exactly <paramref name="at"/>.</summary>
    public bool WaitFor(TimeSpan at) => Until(() => Waiting(at));

    /// <summary>
    /// Waits in real time, ten seconds at most, until timers have been set for exactly <paramref name="at"/> as many times as
    /// <paramref name="times"/>, those since fired or disposed among them, and one is still set for it.
    /// </summary>
    public bool WaitFor(TimeSpan at, int times) => Until(() =>
    {
        lock (_gate)
        {
            return _settings.GetValueOrDefault(at.Ticks) >= times && _timers.Exists(timer => timer.Due == at.Ticks);
        }
    });

    private static bool Until(Func<bool> condition)
    {
        var waiting = Stopwatch.StartNew();
        while (!condition())
        {
            if (waiting.Elapsed > TimeSpan.FromSeconds(10))
            {
                return false;
            }

            Thread.Sleep(2);
        }

        return true;
    }

    /// <summary>
    /// Waits for something to set a timer for exactly <paramref name="at"/>, then moves the clock there; false, with the clock left
    /// where it was, when nothing does.
    /// </summary>
    public bool AdvanceTo(TimeSpan at)
    {
        if (!WaitFor(at))
        {
            return false;
        }

        Advance(at - Now);
        return true;
    }

    /// <summary>
    /// Moves the clock on as time passes: each timer due by then fires at its own moment, earliest first, and so does any set while
    /// firing that falls due by then.
    /// </summary>
    public void Advance(TimeSpan by)
    {
        long target;
        lock (_gate)
        {
            target = _now + by.Ticks;
        }

        while (true)
        {
            ClockTimer? next = null;
            lock (_gate)
            {
                foreach (ClockTimer timer in _timers)
                {
                    if (timer.Due <= target && (next is null || timer.Due < next.Due))
                    {
                        next = timer;
                    }
                }

                if (next is null)
                {
                    _now = Math.Max(_now, target);
                    return;
                }

                _now = Math.Max(_now, next.Due);
                Settle(next, _now);
            }

            next.Fire();
        }
    }

    /// <summary>
    /// Moves the clock on as a computer's moves when it wakes from sleep: the time is there at once, and each timer that fell due on
    /// the way fires once, late, earliest first.
    /// </summary>
    public void Jump(TimeSpan by)
    {
        List<ClockTimer> due;
        lock (_gate)
        {
            _now += by.Ticks;
            due = [.. _timers.Where(timer => timer.Due <= _now).OrderBy(timer => timer.Due)];
            foreach (ClockTimer timer in due)
            {
                Settle(timer, _now);
            }
        }

        foreach (ClockTimer timer in due)
        {
            timer.Fire();
        }
    }

    // A timer that fires is done, unless it repeats: then it is set for its next moment after now.
    private void Settle(ClockTimer timer, long now)
    {
        if (timer.Period <= 0)
        {
            _timers.Remove(timer);
            return;
        }

        while (timer.Due <= now)
        {
            timer.Due += timer.Period;
        }
    }

    private sealed class ClockTimer(TestClock clock, TimerCallback callback, object? state) : ITimer
    {
        public long Due { get; set; }

        public long Period { get; private set; }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (clock._gate)
            {
                clock._timers.Remove(this);
                if (dueTime == Timeout.InfiniteTimeSpan)
                {
                    return true;
                }

                Due = clock._now + Math.Max(0, dueTime.Ticks);
                Period = period == Timeout.InfiniteTimeSpan || period <= TimeSpan.Zero ? 0 : period.Ticks;
                clock._timers.Add(this);
                clock._settings[Due] = clock._settings.GetValueOrDefault(Due) + 1;
                return true;
            }
        }

        public void Fire() => callback(state);

        public void Dispose()
        {
            lock (clock._gate)
            {
                clock._timers.Remove(this);
            }
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }
}
