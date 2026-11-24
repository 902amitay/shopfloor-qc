using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ShopFloorQc.Gateway;

/// <summary>Hosts one long-running polling task per configured device (multi-threaded producers).</summary>
public sealed partial class PollingService : BackgroundService
{
    private readonly GatewayOptions _options;
    private readonly IRegisterReaderFactory _readerFactory;
    private readonly MeasurementChannel _channel;
    private readonly TimeProvider _time;
    private readonly ILoggerFactory _loggerFactory;
    private readonly ILogger<PollingService> _logger;

    /// <summary>Create the service.</summary>
    public PollingService(
        IOptions<GatewayOptions> options,
        IRegisterReaderFactory readerFactory,
        MeasurementChannel channel,
        TimeProvider time,
        ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        _options = options.Value;
        _readerFactory = readerFactory;
        _channel = channel;
        _time = time;
        _loggerFactory = loggerFactory;
        _logger = loggerFactory.CreateLogger<PollingService>();
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        LogStarting(_logger, _options.Devices.Count);
        var readers = new List<IRegisterReader>(_options.Devices.Count);
        try
        {
            // Created inside the try so readers built before a factory failure are still disposed.
            foreach (var device in _options.Devices)
            {
                readers.Add(_readerFactory.Create(device));
            }

            var tasks = _options.Devices.Select((device, i) =>
            {
                var poller = new DevicePoller(device, readers[i], _channel.Writer, _time, _loggerFactory.CreateLogger($"{typeof(DevicePoller).FullName}.{device.Name}"));
                return Task.Run(() => poller.RunAsync(stoppingToken), stoppingToken);
            });
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        finally
        {
            foreach (var reader in readers)
            {
                reader.Dispose();
            }
        }
    }

    [LoggerMessage(EventId = 1000, Level = LogLevel.Information, Message = "Starting Modbus polling for {DeviceCount} device(s)")]
    private static partial void LogStarting(ILogger logger, int deviceCount);
}
