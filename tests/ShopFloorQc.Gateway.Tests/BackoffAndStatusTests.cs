using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using ShopFloorQc.Gateway;

namespace ShopFloorQc.Gateway.Tests;

public class BackoffAndStatusTests
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    /// <summary>Fails the first <c>failures</c> reads, then returns zeros. Signals every call and records its fake time.</summary>
    private sealed class FlakyReader(int failures, TimeProvider time) : IRegisterReader
    {
        private readonly SemaphoreSlim _called = new(0);
        private int _calls;

        public List<DateTimeOffset> CallTimes { get; } = new();

        public Task<ushort[]> ReadRegistersAsync(RegisterArea area, int startAddress, int count, CancellationToken cancellationToken)
        {
            lock (CallTimes)
            {
                CallTimes.Add(time.GetUtcNow());
            }

            var call = Interlocked.Increment(ref _calls);
            _called.Release();
            return call <= failures ? Task.FromException<ushort[]>(new IOException("connection refused")) : Task.FromResult(new ushort[count]);
        }

        public async Task WaitForCallAsync() => Assert.True(await _called.WaitAsync(Wait), "reader was not called in time");

        public bool WasCalledAgain() => _called.Wait(TimeSpan.FromMilliseconds(100));

        public void Dispose() => _called.Dispose();
    }

    [Fact]
    public void ExponentialBackoff_DoublesUpToMax_AndResets()
    {
        var b = new ExponentialBackoff(TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(500));
        var delays = Enumerable.Range(0, 5).Select(_ => b.NextDelay().TotalMilliseconds).ToArray();
        Assert.Equal(new double[] { 100, 200, 400, 500, 500 }, delays);

        b.Reset();
        Assert.Equal(100, b.NextDelay().TotalMilliseconds);
        Assert.Throws<ArgumentOutOfRangeException>(() => new ExponentialBackoff(TimeSpan.Zero, TimeSpan.FromSeconds(1)));
    }

    /// <summary>
    /// Signals when the poller schedules a <see cref="Task.Delay(TimeSpan, TimeProvider, CancellationToken)"/>
    /// (via <see cref="TimeProvider.CreateTimer"/>), so the test can advance the clock only after that timer is registered.
    /// </summary>
    private sealed class SignalingFakeTimeProvider : FakeTimeProvider, IDisposable
    {
        private readonly SemaphoreSlim _delayScheduled = new(0);

        public SignalingFakeTimeProvider(DateTimeOffset start) : base(start)
        {
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = base.CreateTimer(callback, state, dueTime, period);
            _delayScheduled.Release();
            return timer;
        }

        public async Task WaitForDelayAsync() =>
            Assert.True(await _delayScheduled.WaitAsync(Wait), "poller did not schedule a delay in time");

        public void Dispose() => _delayScheduled.Dispose();
    }

    [Fact]
    public async Task Poller_BacksOffExponentially_ThenReturnsToPollInterval()
    {
        using var time = new SignalingFakeTimeProvider(DateTimeOffset.UnixEpoch);
        using var reader = new FlakyReader(failures: 4, time);
        var device = new DeviceOptions { Name = "flaky", RegisterCount = 1, PollIntervalMs = 100, MaxBackoffMs = 500 };
        var status = new DeviceStatusTracker(time).For(device.Name);
        var poller = new DevicePoller(device, reader, new MeasurementChannel(100).Writer, time, NullLogger.Instance, status);
        using var cts = new CancellationTokenSource();
        var run = poller.RunAsync(cts.Token);

        // Expected wait before each subsequent call: 4 failures -> 100, 200, 400, 500 (cap); then success -> 100.
        var expected = new[] { 100, 200, 400, 500, 100 };
        await reader.WaitForCallAsync();
        foreach (var ms in expected)
        {
            // Advance only after Task.Delay has registered its timer; advancing earlier is lost on FakeTimeProvider.
            await time.WaitForDelayAsync();
            time.Advance(TimeSpan.FromMilliseconds(ms - 1));
            Assert.False(reader.WasCalledAgain(), $"called before {ms} ms elapsed");
            time.Advance(TimeSpan.FromMilliseconds(1));
            await reader.WaitForCallAsync();
        }

        await cts.CancelAsync();
        await run;

        var gaps = reader.CallTimes.Zip(reader.CallTimes.Skip(1), (a, b) => (b - a).TotalMilliseconds).ToArray();
        Assert.Equal(expected.Select(e => (double)e), gaps);
        var s = status.Snapshot();
        Assert.Equal(DeviceConnectionState.Connected, s.State);
        Assert.Equal(4, s.Failures);
        Assert.Equal(1, s.Recoveries);
        Assert.Equal(0, s.ConsecutiveFailures);
        Assert.Contains("connection refused", s.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public void DeviceStatus_TracksFailuresRecoveriesAndStalePolls()
    {
        var tracker = new DeviceStatusTracker(TimeProvider.System);
        var s = tracker.For("d");
        var t0 = DateTimeOffset.UnixEpoch;

        Assert.Equal(DeviceConnectionState.Unknown, s.Snapshot().State);
        s.RecordSuccess(t0, fresh: true, TimeSpan.FromMilliseconds(3));
        s.RecordFailure(t0.AddSeconds(1), new TimeoutException("slow"));
        s.RecordFailure(t0.AddSeconds(2), new TimeoutException("slow"));
        Assert.Equal(2, s.Snapshot().ConsecutiveFailures);
        Assert.Equal(DeviceConnectionState.Failing, s.Snapshot().State);

        s.RecordSuccess(t0.AddSeconds(3), fresh: false, TimeSpan.FromMilliseconds(4));
        var snap = s.Snapshot();
        Assert.Equal(DeviceConnectionState.Connected, snap.State);
        Assert.Equal(1, snap.Recoveries);
        Assert.Equal(1, snap.StalePolls);
        Assert.Equal(4, snap.Polls);
        Assert.Equal(t0, snap.LastFreshUpdate); // the stale poll does not count as fresh data
        Assert.Equal(t0.AddSeconds(3), snap.LastSuccess);
        Assert.Same(s, tracker.For("D")); // names are case-insensitive, like the validator
    }
}
