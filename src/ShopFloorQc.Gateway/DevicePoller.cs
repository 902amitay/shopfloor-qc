using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace ShopFloorQc.Gateway;

/// <summary>
/// Polls a single device on a fixed interval: reads the blocks of its <see cref="ReadPlan"/>, skips stale polls
/// (update counter unchanged, issue #30), decodes every mapped characteristic and publishes measurements.
/// Failures are retried with exponential backoff; status, latency and errors are recorded for health and metrics.
/// </summary>
public sealed partial class DevicePoller
{
    // After this many consecutive stale polls the device is reported as frozen (once, until it updates again).
    internal const int FrozenCounterWarningPolls = 10;

    // A forward distance above half the counter range is treated as a backwards jump (device restart), not as missed updates.
    private const int MaxPlausibleCounterAdvance = 32_768;

    private readonly DeviceOptions _device;
    private readonly IRegisterReader _reader;
    private readonly ChannelWriter<Measurement> _writer;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly DeviceStatus _status;
    private readonly ReadPlan _plan;
    private readonly KeyValuePair<string, object?> _deviceTag;
    private readonly Dictionary<string, long> _lastPlausibilityLog = new(StringComparer.Ordinal);
    private ushort? _lastCounter;
    private int _consecutiveStale;

    /// <summary>Create a poller. <paramref name="status"/> defaults to a private status object (tests).</summary>
    public DevicePoller(DeviceOptions device, IRegisterReader reader, ChannelWriter<Measurement> writer, TimeProvider time, ILogger logger, DeviceStatus? status = null)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        if (device.Registers.Count == 0 && device.UpdateCounterAddress is int c && (c < device.StartAddress || c >= device.StartAddress + device.RegisterCount))
        {
            throw new ArgumentException($"UpdateCounterAddress of device '{device.Name}' lies outside the polled block.", nameof(device));
        }

        _status = status ?? new DeviceStatusTracker(time).For(device.Name);
        _plan = ReadPlan.Build(device);
        _deviceTag = new KeyValuePair<string, object?>("device", device.Name);
    }

    /// <summary>Read requests issued per poll.</summary>
    public ReadPlan Plan => _plan;

    /// <summary>Polls skipped because the device update counter had not changed (stale repeats).</summary>
    public long StalePollsSkipped { get; private set; }

    /// <summary>Device updates that were never observed because the counter advanced by more than one between polls.</summary>
    public long DeviceUpdatesMissed { get; private set; }

    /// <summary>Measurements dropped because they decoded to NaN or infinity.</summary>
    public long InvalidValues { get; private set; }

    /// <summary>Finite measurements dropped outside configured plausibility bounds.</summary>
    public long ImplausibleValues { get; private set; }

    /// <summary>Run until cancelled. Read failures are logged and retried with exponential backoff.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromMilliseconds(_device.PollIntervalMs);
        var backoff = new ExponentialBackoff(interval, TimeSpan.FromMilliseconds(_device.MaxBackoffMs));
        while (!cancellationToken.IsCancellationRequested)
        {
            TimeSpan delay;
            try
            {
                await PollOnceAsync(cancellationToken).ConfigureAwait(false);
                backoff.Reset();
                delay = interval;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A device fault must never take down the gateway; it is logged and retried.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                delay = backoff.NextDelay();
                LogPollFailed(_logger, ex, _device.Name, delay.TotalMilliseconds);
            }

            try
            {
                await Task.Delay(delay, _time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Poll once and publish one measurement per mapped characteristic (the update counter is never published).
    /// Returns false when the poll was skipped as a stale repeat of the previous device update.
    /// </summary>
    public async Task<bool> PollOnceAsync(CancellationToken cancellationToken)
    {
        var started = _time.GetTimestamp();
        try
        {
            var fresh = await ReadAndPublishAsync(cancellationToken).ConfigureAwait(false);
            var latency = _time.GetElapsedTime(started);
            _status.RecordSuccess(_time.GetUtcNow(), fresh, latency);
            GatewayTelemetry.PollDuration.Record(latency.TotalSeconds, _deviceTag, new KeyValuePair<string, object?>("outcome", fresh ? "ok" : "stale"));
            return fresh;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _status.RecordFailure(_time.GetUtcNow(), ex);
            GatewayTelemetry.PollDuration.Record(_time.GetElapsedTime(started).TotalSeconds, _deviceTag, new KeyValuePair<string, object?>("outcome", "error"));
            GatewayTelemetry.PollErrors.Add(1, _deviceTag, new KeyValuePair<string, object?>("error.type", ex.GetType().Name));
            throw;
        }
    }

    private async Task<bool> ReadAndPublishAsync(CancellationToken cancellationToken)
    {
        var data = new ushort[_plan.Blocks.Count][];
        for (var b = 0; b < _plan.Blocks.Count; b++)
        {
            var block = _plan.Blocks[b];
            var words = await _reader.ReadRegistersAsync(block.Area, block.Start, block.Count, cancellationToken).ConfigureAwait(false);
            if (words.Length != block.Count)
            {
                throw new InvalidDataException($"Device '{_device.Name}' returned {words.Length} registers for {block.Area} {block.Start}, expected {block.Count}.");
            }

            data[b] = words;

            // The counter block is read first: a stale poll costs one request, not the whole plan.
            if (b == 0 && _plan.Counter is var (cb, co) && !IsNewUpdate(data[cb][co]))
            {
                return false;
            }
        }

        var timestamp = _time.GetUtcNow();
        for (var i = 0; i < _plan.Registers.Count; i++)
        {
            var map = _plan.Registers[i];
            var (block, offset) = _plan.Locations[i];
            var value = RegisterDecoder.Decode(data[block].AsSpan(offset, map.Width), map, _device.WordOrder);
            if (!double.IsFinite(value))
            {
                InvalidValues++;
                GatewayTelemetry.InvalidValues.Add(1, _deviceTag);
                LogInvalidValue(_logger, _device.Name, map.Characteristic);
                continue;
            }

            if (!map.IsPlausible(value))
            {
                ImplausibleValues++;
                GatewayTelemetry.ImplausibleValues.Add(1, _deviceTag);
                var now = _time.GetTimestamp();
                if (!_lastPlausibilityLog.TryGetValue(map.Characteristic, out var last)
                    || _time.GetElapsedTime(last, now) >= TimeSpan.FromMinutes(1))
                {
                    _lastPlausibilityLog[map.Characteristic] = now;
                    LogImplausibleValue(_logger, _device.Name, map.Characteristic, value);
                }

                continue;
            }

            await _writer.WriteAsync(new Measurement(_device.Name, map.Characteristic, map.Area, map.Address, value, timestamp), cancellationToken).ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>
    /// Compare the device update counter with the previous poll. Equal means the device has not refreshed its
    /// registers since the last poll (stale). A forward distance greater than one (modulo 65536) means updates were
    /// missed because the poll interval is longer than the device's update interval.
    /// </summary>
    private bool IsNewUpdate(ushort counter)
    {
        var previous = _lastCounter;
        _lastCounter = counter;
        if (previous is not ushort last)
        {
            return true; // first poll after start (or after the poller was recreated)
        }

        if (counter == last)
        {
            StalePollsSkipped++;
            GatewayTelemetry.StalePollsSkipped.Add(1, _deviceTag);
            LogStaleSkipped(_logger, _device.Name, counter);
            if (++_consecutiveStale == FrozenCounterWarningPolls)
            {
                LogCounterFrozen(_logger, _device.Name, counter, FrozenCounterWarningPolls);
            }

            return false;
        }

        _consecutiveStale = 0;
        var advanced = unchecked((ushort)(counter - last)); // wraps 65535 -> 0 correctly
        if (advanced > MaxPlausibleCounterAdvance)
        {
            LogCounterReset(_logger, _device.Name, last, counter); // counter went backwards: device restart
        }
        else if (advanced > 1)
        {
            DeviceUpdatesMissed += advanced - 1;
            GatewayTelemetry.DeviceUpdatesMissed.Add(advanced - 1, _deviceTag);
        }

        return true;
    }

    [LoggerMessage(EventId = 1001, Level = LogLevel.Warning, Message = "Polling device {Device} failed; retrying in {BackoffMs} ms")]
    private static partial void LogPollFailed(ILogger logger, Exception exception, string device, double backoffMs);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Debug, Message = "Device {Device} update counter unchanged ({Counter}); stale poll skipped")]
    private static partial void LogStaleSkipped(ILogger logger, string device, ushort counter);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Information, Message = "Device {Device} update counter jumped back from {Previous} to {Current}; assuming device restart")]
    private static partial void LogCounterReset(ILogger logger, string device, ushort previous, ushort current);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Warning, Message = "Device {Device} update counter stuck at {Counter} for {Polls} consecutive polls; no new measurements are being published")]
    private static partial void LogCounterFrozen(ILogger logger, string device, ushort counter, int polls);

    [LoggerMessage(EventId = 1005, Level = LogLevel.Debug, Message = "Device {Device} characteristic {Characteristic} decoded to NaN/infinity; value dropped")]
    private static partial void LogInvalidValue(ILogger logger, string device, string characteristic);

    [LoggerMessage(EventId = 1006, Level = LogLevel.Warning, Message = "Device {Device} characteristic {Characteristic} value {Value} is outside its configured plausibility bounds; value dropped")]
    private static partial void LogImplausibleValue(ILogger logger, string device, string characteristic, double value);
}
