using System.Threading.Channels;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShopFloorQc.Storage;

namespace ShopFloorQc.Gateway;

/// <summary>One record waiting to be written; exactly one property is set.</summary>
internal readonly record struct PersistenceItem(MeasurementRecord? Measurement, ViolationRecord? Violation, LimitsRecord? Limits);

/// <summary>
/// Bounded queue between the SPC monitor and <see cref="PersistenceService"/>. Enqueueing never blocks the
/// SPC loop: when the queue is full the oldest record is dropped and counted.
/// </summary>
public sealed partial class PersistenceBuffer
{
    private readonly Channel<PersistenceItem> _channel;
    private readonly ILogger<PersistenceBuffer> _logger;
    private long _dropped;
    private long _failedWrites;
    private int _consecutiveFailures;
    private string? _lastError;

    /// <summary>Create the queue with <see cref="StorageOptions.QueueCapacity"/>.</summary>
    public PersistenceBuffer(IOptions<StorageOptions> options, ILogger<PersistenceBuffer> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _logger = logger;
        Capacity = options.Value.QueueCapacity;
        _channel = Channel.CreateBounded<PersistenceItem>(
            new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true },
            _ => CountDropped(1));
    }

    /// <summary>Configured capacity.</summary>
    public int Capacity { get; }

    /// <summary>Records waiting to be written.</summary>
    public int Depth => _channel.Reader.Count;

    /// <summary>Records dropped (queue full or a batch that failed all attempts).</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    /// <summary>Failed write attempts since start.</summary>
    public long FailedWrites => Interlocked.Read(ref _failedWrites);

    /// <summary>Failed write attempts since the last successful write.</summary>
    public int ConsecutiveFailures => Volatile.Read(ref _consecutiveFailures);

    /// <summary>Type of the last write error (no message: it can contain connection details).</summary>
    public string? LastError => Volatile.Read(ref _lastError);

    internal ChannelReader<PersistenceItem> Reader => _channel.Reader;

    internal void Enqueue(MeasurementRecord m) => _channel.Writer.TryWrite(new PersistenceItem(m, null, null));

    internal void Enqueue(ViolationRecord v) => _channel.Writer.TryWrite(new PersistenceItem(null, v, null));

    internal void Enqueue(LimitsRecord l) => _channel.Writer.TryWrite(new PersistenceItem(null, null, l));

    internal void CountDropped(long count)
    {
        var total = Interlocked.Add(ref _dropped, count);
        GatewayTelemetry.PersistenceDropped.Add(count);
        if (total == count || total / 1000 != (total - count) / 1000)
        {
            LogDropped(_logger, total);
        }
    }

    internal void RecordFailure(Exception error)
    {
        Interlocked.Increment(ref _failedWrites);
        Interlocked.Increment(ref _consecutiveFailures);
        Volatile.Write(ref _lastError, error.GetType().Name);
        GatewayTelemetry.PersistenceWriteErrors.Add(1, new KeyValuePair<string, object?>("error.type", error.GetType().Name));
    }

    internal void RecordSuccess() => Volatile.Write(ref _consecutiveFailures, 0);

    [LoggerMessage(EventId = 1300, Level = LogLevel.Warning, Message = "Persistence: {Total} record(s) dropped so far (queue full or write failed)")]
    private static partial void LogDropped(ILogger logger, long total);
}

/// <summary>
/// Writes queued measurements, violations and frozen limits to the <see cref="IQcStore"/> in batches, and the
/// device status snapshots every <see cref="StorageOptions.StatusIntervalMs"/>. A failed batch is retried with
/// backoff up to <see cref="StorageOptions.MaxWriteAttempts"/> times, then dropped and counted, so a database
/// outage never stops polling or SPC.
/// </summary>
public sealed partial class PersistenceService : BackgroundService
{
    private readonly PersistenceBuffer _queue;
    private readonly IQcStore _store;
    private readonly DeviceStatusTracker _tracker;
    private readonly TimeProvider _time;
    private readonly StorageOptions _options;
    private readonly ILogger<PersistenceService> _logger;
    private DateTimeOffset _lastStatusWrite = DateTimeOffset.MinValue;

    /// <summary>Create the service.</summary>
    public PersistenceService(PersistenceBuffer queue, IQcStore store, DeviceStatusTracker tracker, TimeProvider time, IOptions<StorageOptions> options, ILogger<PersistenceService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _queue = queue;
        _store = store;
        _tracker = tracker;
        _time = time;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var flushInterval = TimeSpan.FromMilliseconds(_options.FlushIntervalMs);
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(flushInterval, _time, stoppingToken).ConfigureAwait(false);
                await FlushAsync(stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down: final best-effort flush below
        }

        using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        try
        {
            await FlushAsync(shutdown.Token, final: true).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            LogShutdownFlushTimeout(_logger, _queue.Depth);
        }
    }

    /// <summary>Write everything queued now (in batches) and the device statuses when due.</summary>
    internal async Task FlushAsync(CancellationToken cancellationToken, bool final = false)
    {
        while (TryTakeBatch(out var batch))
        {
            await WriteWithRetryAsync(batch.Count, ct => WriteBatchAsync(batch, ct), final, cancellationToken).ConfigureAwait(false);
        }

        var now = _time.GetUtcNow();
        if (final || now - _lastStatusWrite >= TimeSpan.FromMilliseconds(_options.StatusIntervalMs))
        {
            var statuses = _tracker.Snapshot();
            if (statuses.Count == 0)
            {
                return;
            }

            await WriteWithRetryAsync(statuses.Count, async ct =>
            {
                foreach (var s in statuses)
                {
                    await _store.UpsertDeviceStatusAsync(
                        new DeviceStatusRecord(s.Device, s.State.ToString(), s.LastSuccess, s.LastFreshUpdate, s.ConsecutiveFailures, now), ct).ConfigureAwait(false);
                }
            }, final, cancellationToken).ConfigureAwait(false);
            _lastStatusWrite = now;
        }
    }

    private bool TryTakeBatch(out List<PersistenceItem> batch)
    {
        batch = new List<PersistenceItem>();
        while (batch.Count < _options.BatchSize && _queue.Reader.TryRead(out var item))
        {
            batch.Add(item);
        }

        return batch.Count > 0;
    }

    private async Task WriteBatchAsync(List<PersistenceItem> batch, CancellationToken cancellationToken)
    {
        var measurements = batch.Where(i => i.Measurement is not null).Select(i => i.Measurement!).ToList();
        var violations = batch.Where(i => i.Violation is not null).Select(i => i.Violation!).ToList();
        await _store.AddMeasurementsAsync(measurements, cancellationToken).ConfigureAwait(false);
        await _store.AddViolationsAsync(violations, cancellationToken).ConfigureAwait(false);
        foreach (var limits in batch.Where(i => i.Limits is not null).Select(i => i.Limits!))
        {
            await _store.UpsertLimitsAsync(limits, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task WriteWithRetryAsync(int count, Func<CancellationToken, Task> write, bool final, CancellationToken cancellationToken)
    {
        var attempts = final ? 1 : _options.MaxWriteAttempts;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await write(cancellationToken).ConfigureAwait(false);
                _queue.RecordSuccess();
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                _queue.RecordFailure(ex);
                if (attempt >= attempts)
                {
                    LogBatchDropped(_logger, count, attempt, ex.GetType().Name);
                    _queue.CountDropped(count);
                    return;
                }

                var delay = TimeSpan.FromMilliseconds(Math.Min(30_000, 250 * Math.Pow(2, attempt - 1)));
                LogWriteFailed(_logger, attempt, attempts, ex.GetType().Name, delay.TotalMilliseconds);
                await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 1301, Level = LogLevel.Warning, Message = "Persistence write failed (attempt {Attempt}/{MaxAttempts}, {ErrorType}); retrying in {DelayMs} ms")]
    private static partial void LogWriteFailed(ILogger logger, int attempt, int maxAttempts, string errorType, double delayMs);

    [LoggerMessage(EventId = 1302, Level = LogLevel.Error, Message = "Persistence: dropped {Count} record(s) after {Attempts} failed attempt(s) ({ErrorType})")]
    private static partial void LogBatchDropped(ILogger logger, int count, int attempts, string errorType);

    [LoggerMessage(EventId = 1303, Level = LogLevel.Warning, Message = "Persistence: shutdown flush timed out with {Depth} record(s) queued")]
    private static partial void LogShutdownFlushTimeout(ILogger logger, int depth);
}

/// <summary>Degraded while writes to the store are failing or records have been dropped since the last check.</summary>
public sealed class PersistenceHealthCheck(PersistenceBuffer queue) : IHealthCheck
{
    private long _lastDropped;

    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var dropped = queue.DroppedCount;
        var newlyDropped = dropped - Interlocked.Exchange(ref _lastDropped, dropped);
        var data = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["depth"] = queue.Depth,
            ["capacity"] = queue.Capacity,
            ["dropped"] = dropped,
            ["consecutiveFailures"] = queue.ConsecutiveFailures,
        };
        if (queue.ConsecutiveFailures > 0)
        {
            return Task.FromResult(HealthCheckResult.Degraded($"Store writes failing ({queue.LastError})", data: data));
        }

        return Task.FromResult(newlyDropped > 0
            ? HealthCheckResult.Degraded($"{newlyDropped} record(s) dropped since last check", data: data)
            : HealthCheckResult.Healthy("Store writes OK", data));
    }
}
