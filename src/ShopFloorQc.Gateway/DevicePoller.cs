using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace ShopFloorQc.Gateway;

/// <summary>Polls a single device on a fixed interval and publishes scaled measurements.</summary>
public sealed partial class DevicePoller
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    // A forward distance above half the counter range is treated as a backwards jump (device restart), not as missed updates.
    private const int MaxPlausibleCounterAdvance = 32_768;

    // After this many consecutive stale polls the device is reported as frozen (once, until it updates again).
    internal const int FrozenCounterWarningPolls = 10;

    private readonly DeviceOptions _device;
    private readonly IRegisterReader _reader;
    private readonly ChannelWriter<Measurement> _writer;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly int _counterIndex;
    private ushort? _lastCounter;
    private int _consecutiveStale;

    /// <summary>Create a poller.</summary>
    public DevicePoller(DeviceOptions device, IRegisterReader reader, ChannelWriter<Measurement> writer, TimeProvider time, ILogger logger)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _counterIndex = device.UpdateCounterAddress is int counter ? counter - device.StartAddress : -1;
        if (_counterIndex >= device.RegisterCount)
        {
            throw new ArgumentException($"UpdateCounterAddress of device '{device.Name}' lies outside the polled block.", nameof(device));
        }
    }

    /// <summary>Polls skipped because the device update counter had not changed (stale repeats).</summary>
    public long StalePollsSkipped { get; private set; }

    /// <summary>Device updates that were never observed because the counter advanced by more than one between polls.</summary>
    public long DeviceUpdatesMissed { get; private set; }

    /// <summary>Run until cancelled. Read failures are logged and retried with exponential backoff.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var interval = TimeSpan.FromMilliseconds(_device.PollIntervalMs);
        var backoff = interval;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await PollOnceAsync(cancellationToken).ConfigureAwait(false);
                backoff = interval;
                await Task.Delay(interval, _time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
#pragma warning disable CA1031 // A device fault must never take down the gateway; it is logged and retried.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogPollFailed(_logger, ex, _device.Name, backoff.TotalMilliseconds);
                try
                {
                    await Task.Delay(backoff, _time, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                backoff = TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, MaxBackoff.Ticks));
            }
        }
    }

    /// <summary>
    /// Read once and publish one measurement per register (the update counter register, if configured, is
    /// not published). Returns false when the poll was skipped as a stale repeat of the previous device update.
    /// </summary>
    public async Task<bool> PollOnceAsync(CancellationToken cancellationToken)
    {
        var raw = await _reader.ReadHoldingRegistersAsync(cancellationToken).ConfigureAwait(false);
        if (raw.Length != _device.RegisterCount)
        {
            throw new InvalidDataException($"Device '{_device.Name}' returned {raw.Length} registers, expected {_device.RegisterCount}.");
        }

        if (_counterIndex >= 0 && !IsNewUpdate(unchecked((ushort)raw[_counterIndex])))
        {
            return false;
        }

        var timestamp = _time.GetUtcNow();
        for (var i = 0; i < raw.Length; i++)
        {
            if (i == _counterIndex)
            {
                continue;
            }

            var measurement = new Measurement(_device.Name, _device.StartAddress + i, raw[i] * _device.Scale, timestamp);
            await _writer.WriteAsync(measurement, cancellationToken).ConfigureAwait(false);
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
            GatewayTelemetry.StalePollsSkipped.Add(1, new KeyValuePair<string, object?>("device", _device.Name));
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
            GatewayTelemetry.DeviceUpdatesMissed.Add(advanced - 1, new KeyValuePair<string, object?>("device", _device.Name));
        }

        return true;
    }

    [LoggerMessage(EventId = 1001, Level = LogLevel.Warning, Message = "Polling device {Device} failed; retrying in {BackoffMs} ms")]
    private static partial void LogPollFailed(ILogger logger, Exception exception, string device, double backoffMs);

    [LoggerMessage(EventId = 1004, Level = LogLevel.Warning, Message = "Device {Device} update counter stuck at {Counter} for {Polls} consecutive polls; no new measurements are being published")]
    private static partial void LogCounterFrozen(ILogger logger, string device, ushort counter, int polls);

    [LoggerMessage(EventId = 1003, Level = LogLevel.Information, Message = "Device {Device} update counter jumped back from {Previous} to {Current}; assuming device restart")]
    private static partial void LogCounterReset(ILogger logger, string device, ushort previous, ushort current);

    [LoggerMessage(EventId = 1002, Level = LogLevel.Debug, Message = "Device {Device} update counter unchanged ({Counter}); stale poll skipped")]
    private static partial void LogStaleSkipped(ILogger logger, string device, ushort counter);
}
