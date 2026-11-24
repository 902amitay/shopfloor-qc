using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace ShopFloorQc.Gateway;

/// <summary>Polls a single device on a fixed interval and publishes scaled measurements.</summary>
public sealed partial class DevicePoller
{
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    private readonly DeviceOptions _device;
    private readonly IRegisterReader _reader;
    private readonly ChannelWriter<Measurement> _writer;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <summary>Create a poller.</summary>
    public DevicePoller(DeviceOptions device, IRegisterReader reader, ChannelWriter<Measurement> writer, TimeProvider time, ILogger logger)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _reader = reader ?? throw new ArgumentNullException(nameof(reader));
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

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

    /// <summary>Read once and publish one measurement per register.</summary>
    public async Task PollOnceAsync(CancellationToken cancellationToken)
    {
        var raw = await _reader.ReadHoldingRegistersAsync(cancellationToken).ConfigureAwait(false);
        var timestamp = _time.GetUtcNow();
        for (var i = 0; i < raw.Length; i++)
        {
            var measurement = new Measurement(_device.Name, _device.StartAddress + i, raw[i] * _device.Scale, timestamp);
            await _writer.WriteAsync(measurement, cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 1001, Level = LogLevel.Warning, Message = "Polling device {Device} failed; retrying in {BackoffMs} ms")]
    private static partial void LogPollFailed(ILogger logger, Exception exception, string device, double backoffMs);
}
