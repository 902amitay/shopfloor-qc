using System.Collections.Concurrent;

namespace ShopFloorQc.Gateway;

/// <summary>Connection state of a device as seen by its poller.</summary>
public enum DeviceConnectionState
{
    /// <summary>No poll has completed yet.</summary>
    Unknown,

    /// <summary>The last poll succeeded.</summary>
    Connected,

    /// <summary>The last poll failed; the poller is backing off and reconnecting.</summary>
    Failing,
}

/// <summary>Point-in-time copy of a device's polling status.</summary>
public sealed record DeviceStatusSnapshot(
    string Device,
    DeviceConnectionState State,
    DateTimeOffset? LastSuccess,
    DateTimeOffset? LastFreshUpdate,
    DateTimeOffset? LastFailure,
    string? LastError,
    int ConsecutiveFailures,
    long Polls,
    long Failures,
    long Recoveries,
    long StalePolls,
    TimeSpan? LastLatency);

/// <summary>Thread-safe polling status of one device, written by its poller and read by health checks and gauges.</summary>
public sealed class DeviceStatus
{
    private readonly object _gate = new();
    private DeviceConnectionState _state;
    private DateTimeOffset? _lastSuccess;
    private DateTimeOffset? _lastFresh;
    private DateTimeOffset? _lastFailure;
    private string? _lastError;
    private int _consecutiveFailures;
    private long _polls;
    private long _failures;
    private long _recoveries;
    private long _stale;
    private TimeSpan? _lastLatency;

    internal DeviceStatus(string device) => Device = device;

    /// <summary>Device name.</summary>
    public string Device { get; }

    /// <summary>Record a successful poll. <paramref name="fresh"/> is false when the poll was skipped as stale.</summary>
    public void RecordSuccess(DateTimeOffset now, bool fresh, TimeSpan latency)
    {
        lock (_gate)
        {
            if (_state == DeviceConnectionState.Failing)
            {
                _recoveries++;
            }

            _state = DeviceConnectionState.Connected;
            _polls++;
            _lastSuccess = now;
            _lastLatency = latency;
            _consecutiveFailures = 0;
            if (fresh)
            {
                _lastFresh = now;
            }
            else
            {
                _stale++;
            }
        }
    }

    /// <summary>Record a failed poll.</summary>
    public void RecordFailure(DateTimeOffset now, Exception error)
    {
        ArgumentNullException.ThrowIfNull(error);
        lock (_gate)
        {
            _state = DeviceConnectionState.Failing;
            _polls++;
            _failures++;
            _consecutiveFailures++;
            _lastFailure = now;
            _lastError = $"{error.GetType().Name}: {error.Message}";
        }
    }

    /// <summary>Copy the current status.</summary>
    public DeviceStatusSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new DeviceStatusSnapshot(Device, _state, _lastSuccess, _lastFresh, _lastFailure, _lastError, _consecutiveFailures, _polls, _failures, _recoveries, _stale, _lastLatency);
        }
    }
}

/// <summary>Registry of <see cref="DeviceStatus"/> per device (singleton).</summary>
public sealed class DeviceStatusTracker
{
    private readonly ConcurrentDictionary<string, DeviceStatus> _devices = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Create a tracker; <paramref name="time"/> stamps <see cref="StartedAt"/>.</summary>
    public DeviceStatusTracker(TimeProvider time) => StartedAt = (time ?? throw new ArgumentNullException(nameof(time))).GetUtcNow();

    /// <summary>When the tracker (gateway) started; used for the start-up grace period of health checks.</summary>
    public DateTimeOffset StartedAt { get; }

    /// <summary>Status object for a device (created on first use).</summary>
    public DeviceStatus For(string device) => _devices.GetOrAdd(device, static name => new DeviceStatus(name));

    /// <summary>Snapshots of all devices seen so far.</summary>
    public IReadOnlyList<DeviceStatusSnapshot> Snapshot() => _devices.Values.Select(d => d.Snapshot()).OrderBy(s => s.Device, StringComparer.Ordinal).ToList();
}
