using Microsoft.Extensions.Time.Testing;

namespace ShopFloorQc.Gateway.IntegrationTests;

/// <summary>
/// Fake clock for tests that mix real socket I/O with time-based logic (issue #44). Time never moves on its own; the test
/// waits until the code under test has parked on its timers (e.g. a poller waiting out its backoff) and then jumps to
/// the next due time. Thresholds such as backoff delays and staleness are therefore checked on exact simulated times,
/// however slow the machine or the thread pool is, while I/O still runs for real and is awaited event-driven.
/// </summary>
internal sealed class SteppedTimeProvider : TimeProvider, IDisposable
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);

    private readonly FakeTimeProvider _fake = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
    private readonly List<Timer> _pending = new();
    private readonly SemaphoreSlim _changed = new(0);

    private bool _disposed;

    /// <summary>Delays of the timers created so far, in creation order.</summary>
    public List<TimeSpan> Created { get; } = new();

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_pending)
        {
            _disposed = true;
        }

        _changed.Dispose();
    }

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => _fake.GetUtcNow();

    /// <inheritdoc />
    public override long GetTimestamp() => _fake.GetTimestamp();

    /// <inheritdoc />
    public override long TimestampFrequency => _fake.TimestampFrequency;

    /// <inheritdoc />
    public override TimeZoneInfo LocalTimeZone => _fake.LocalTimeZone;

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);
        if (period != Timeout.InfiniteTimeSpan)
        {
            throw new NotSupportedException("Only one-shot timers (Task.Delay, CancelAfter) are supported.");
        }

        var timer = new Timer(this, GetUtcNow() + dueTime);
        timer.Inner = _fake.CreateTimer(
            s =>
            {
                timer.Remove();
                callback(s);
            },
            state,
            dueTime,
            period);
        lock (_pending)
        {
            Created.Add(dueTime);
            _pending.Add(timer);
            Signal();
        }

        return timer;
    }

    /// <summary>Wait (event-driven, real deadline) until at least <paramref name="count"/> timers are pending.</summary>
    public async Task WaitForPendingAsync(int count, string what)
    {
        var deadline = DateTime.UtcNow + Deadline;
        while (true)
        {
            lock (_pending)
            {
                if (_pending.Count >= count)
                {
                    return;
                }
            }

            var left = deadline - DateTime.UtcNow;
            if (left <= TimeSpan.Zero || !await _changed.WaitAsync(left))
            {
                Assert.Fail($"Timed out after {Deadline.TotalSeconds} s (real time) waiting for {count} pending timer(s): {what}. Pending now: {PendingCount}.");
            }
        }
    }

    /// <summary>Number of timers that are scheduled and have not fired or been disposed.</summary>
    public int PendingCount
    {
        get
        {
            lock (_pending)
            {
                return _pending.Count;
            }
        }
    }

    /// <summary>Move the clock to the earliest pending due time (firing that timer) and return the step taken.</summary>
    public TimeSpan AdvanceToNextDue()
    {
        DateTimeOffset next;
        lock (_pending)
        {
            if (_pending.Count == 0)
            {
                throw new InvalidOperationException("No pending timer.");
            }

            next = _pending.Min(t => t.DueAt);
        }

        var step = next - GetUtcNow();
        if (step > TimeSpan.Zero)
        {
            _fake.Advance(step);
        }

        return step;
    }

    /// <summary>
    /// Run the simulation: whenever <paramref name="parked"/> timers are pending (every poller is waiting), jump to the
    /// next due time; stop as soon as <paramref name="condition"/> holds. Fails after <paramref name="maxSteps"/> steps.
    /// </summary>
    public async Task StepUntilAsync(Func<bool> condition, int parked, string what, int maxSteps = 1_000)
    {
        for (var i = 0; i < maxSteps; i++)
        {
            await WaitForPendingAsync(parked, what);
            if (condition())
            {
                return;
            }

            AdvanceToNextDue();
        }

        Assert.Fail($"Condition not reached within {maxSteps} simulated steps: {what}. Simulated time: {GetUtcNow():O}.");
    }

    // Called with _pending locked.
    private void Signal()
    {
        if (!_disposed)
        {
            _changed.Release();
        }
    }

    private sealed class Timer(SteppedTimeProvider owner, DateTimeOffset dueAt) : ITimer
    {
        public ITimer? Inner { get; set; }

        public DateTimeOffset DueAt { get; } = dueAt;

        public bool Change(TimeSpan dueTime, TimeSpan period) => throw new NotSupportedException("Timers are one-shot here.");

        public void Dispose()
        {
            Remove();
            Inner?.Dispose();
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        public void Remove()
        {
            lock (owner._pending)
            {
                if (owner._pending.Remove(this))
                {
                    owner.Signal();
                }
            }
        }
    }
}
