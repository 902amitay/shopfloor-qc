using System.Diagnostics;
using ShopFloorQc.Storage;

namespace ShopFloorQc.LoadTest;

internal sealed class WriteLatency
{
    private readonly Lock _gate = new();
    private readonly List<double> _milliseconds = [];
    private long _count;
    private double _sum;
    private double _max;

    public void Reset()
    {
        lock (_gate) { _milliseconds.Clear(); _count = 0; _sum = 0; _max = 0; }
    }

    public async Task MeasureAsync(Func<Task> write)
    {
        long start = Stopwatch.GetTimestamp();
        try { await write().ConfigureAwait(false); }
        finally
        {
            double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            lock (_gate)
            {
                _count++;
                _sum += ms;
                _max = Math.Max(_max, ms);
                if (_milliseconds.Count == 100_000) _milliseconds.RemoveRange(0, 50_000);
                _milliseconds.Add(ms);
            }
        }
    }

    public object Snapshot()
    {
        lock (_gate)
        {
            var sorted = _milliseconds.Order().ToArray();
            return new
            {
                count = _count, samples = sorted.Length, meanMs = _count == 0 ? 0 : _sum / _count,
                p95Ms = sorted.Length == 0 ? 0 : sorted[(int)Math.Ceiling(sorted.Length * 0.95) - 1],
                maxMs = _max
            };
        }
    }
}

internal sealed class TimedStore(IQcStore inner, WriteLatency latency) : IQcStore
{
    public Task AddMeasurementsAsync(IReadOnlyCollection<MeasurementRecord> rows, CancellationToken ct) =>
        latency.MeasureAsync(() => inner.AddMeasurementsAsync(rows, ct));
    public Task AddViolationsAsync(IReadOnlyCollection<ViolationRecord> rows, CancellationToken ct) =>
        latency.MeasureAsync(() => inner.AddViolationsAsync(rows, ct));
    public Task UpsertLimitsAsync(LimitsRecord row, CancellationToken ct) =>
        latency.MeasureAsync(() => inner.UpsertLimitsAsync(row, ct));
    public Task UpsertDeviceStatusAsync(DeviceStatusRecord row, CancellationToken ct) =>
        latency.MeasureAsync(() => inner.UpsertDeviceStatusAsync(row, ct));
    public Task<IReadOnlyList<DeviceStatusRecord>> ListDevicesAsync(CancellationToken ct) => inner.ListDevicesAsync(ct);
    public Task<IReadOnlyList<CharacteristicSummary>> ListCharacteristicsAsync(string? device, CancellationToken ct) =>
        inner.ListCharacteristicsAsync(device, ct);
    public Task<IReadOnlyList<MeasurementRecord>> GetMeasurementsAsync(string device, string characteristic, QueryWindow window, CancellationToken ct) =>
        inner.GetMeasurementsAsync(device, characteristic, window, ct);
    public Task<LimitsRecord?> GetLimitsAsync(string device, string characteristic, CancellationToken ct) =>
        inner.GetLimitsAsync(device, characteristic, ct);
    public Task<IReadOnlyList<ViolationRecord>> ListViolationsAsync(string? device, string? characteristic, QueryWindow window, CancellationToken ct) =>
        inner.ListViolationsAsync(device, characteristic, window, ct);
    public Task<IReadOnlyList<AlertRecord>> ListAlertsAsync(string? state, string? device, QueryWindow window, CancellationToken ct) =>
        inner.ListAlertsAsync(state, device, window, ct);
    public Task<AcknowledgeAlertResult> AcknowledgeAlertAsync(long id, string acknowledgedBy, string? note, DateTimeOffset acknowledgedAt, CancellationToken ct) =>
        inner.AcknowledgeAlertAsync(id, acknowledgedBy, note, acknowledgedAt, ct);
    public Task<bool> PingAsync(CancellationToken ct) => inner.PingAsync(ct);
}
