namespace ShopFloorQc.Storage;

/// <summary>
/// Thread-safe in-memory <see cref="IQcStore"/> for tests and local development. Keeps at most
/// <see cref="MaxMeasurementsPerCharacteristic"/> measurements per characteristic and <see cref="MaxViolations"/>
/// violations (oldest dropped). Not shared between processes.
/// </summary>
public sealed class InMemoryQcStore : IQcStore
{
    /// <summary>Retention per characteristic.</summary>
    public const int MaxMeasurementsPerCharacteristic = 100_000;

    /// <summary>Retention for violations.</summary>
    public const int MaxViolations = 100_000;

    private readonly object _gate = new();
    private readonly Dictionary<(string, string), List<MeasurementRecord>> _measurements = new();
    private readonly Dictionary<(string, string), LimitsRecord> _limits = new();
    private readonly Dictionary<string, DeviceStatusRecord> _devices = new(StringComparer.Ordinal);
    private readonly List<ViolationRecord> _violations = new();

    /// <inheritdoc />
    public Task AddMeasurementsAsync(IReadOnlyCollection<MeasurementRecord> measurements, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        lock (_gate)
        {
            foreach (var m in measurements)
            {
                var key = (m.Device, m.Characteristic);
                if (!_measurements.TryGetValue(key, out var list))
                {
                    list = new List<MeasurementRecord>();
                    _measurements[key] = list;
                }

                list.Add(m);
                if (list.Count > MaxMeasurementsPerCharacteristic)
                {
                    list.RemoveRange(0, list.Count - MaxMeasurementsPerCharacteristic);
                }
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task AddViolationsAsync(IReadOnlyCollection<ViolationRecord> violations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(violations);
        lock (_gate)
        {
            _violations.AddRange(violations);
            if (_violations.Count > MaxViolations)
            {
                _violations.RemoveRange(0, _violations.Count - MaxViolations);
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task UpsertLimitsAsync(LimitsRecord limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(limits);
        lock (_gate)
        {
            _limits[(limits.Device, limits.Characteristic)] = limits;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task UpsertDeviceStatusAsync(DeviceStatusRecord status, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(status);
        lock (_gate)
        {
            _devices[status.Device] = status;
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DeviceStatusRecord>> ListDevicesAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<DeviceStatusRecord>>(_devices.Values.OrderBy(d => d.Device, StringComparer.Ordinal).ToList());
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<CharacteristicSummary>> ListCharacteristicsAsync(string? device, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            IReadOnlyList<CharacteristicSummary> result = _measurements
                .Where(kv => device is null || kv.Key.Item1 == device)
                .Select(kv => new CharacteristicSummary(kv.Key.Item1, kv.Key.Item2, kv.Value.Count, kv.Value.Count == 0 ? null : kv.Value.Max(m => m.Timestamp)))
                .OrderBy(c => c.Device, StringComparer.Ordinal)
                .ThenBy(c => c.Characteristic, StringComparer.Ordinal)
                .ToList();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<MeasurementRecord>> GetMeasurementsAsync(string device, string characteristic, QueryWindow window, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(window);
        lock (_gate)
        {
            if (!_measurements.TryGetValue((device, characteristic), out var list))
            {
                return Task.FromResult<IReadOnlyList<MeasurementRecord>>(Array.Empty<MeasurementRecord>());
            }

            IReadOnlyList<MeasurementRecord> result = list
                .Where(m => InWindow(m.Timestamp, window))
                .OrderByDescending(m => m.Timestamp)
                .Take(window.Limit)
                .Reverse()
                .ToList();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<LimitsRecord?> GetLimitsAsync(string device, string characteristic, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            return Task.FromResult(_limits.TryGetValue((device, characteristic), out var l) ? l : null);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<ViolationRecord>> ListViolationsAsync(string? device, string? characteristic, QueryWindow window, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(window);
        lock (_gate)
        {
            IReadOnlyList<ViolationRecord> result = _violations
                .Where(v => (device is null || v.Device == device) && (characteristic is null || v.Characteristic == characteristic) && InWindow(v.Timestamp, window))
                .OrderByDescending(v => v.Timestamp)
                .Take(window.Limit)
                .ToList();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<bool> PingAsync(CancellationToken cancellationToken) => Task.FromResult(true);

    private static bool InWindow(DateTimeOffset t, QueryWindow w) => (w.From is null || t >= w.From) && (w.To is null || t < w.To);
}
