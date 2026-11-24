using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ShopFloorQc.Gateway;

/// <summary>
/// Bounded multi-producer / single-consumer channel between device pollers and consumers.
/// When full, the oldest measurement is dropped; every drop is counted (<see cref="DroppedCount"/> and the
/// <c>shopfloorqc.gateway.measurements.dropped</c> metric) and logged on the first drop and every 1000th.
/// </summary>
public sealed partial class MeasurementChannel
{
    /// <summary>Meter name for gateway metrics (same as <see cref="GatewayTelemetry.MeterName"/>).</summary>
    public const string MeterName = GatewayTelemetry.MeterName;

    private readonly ILogger _logger;
    private long _dropped;

    /// <summary>Create the channel with the configured capacity.</summary>
    public MeasurementChannel(IOptions<GatewayOptions> options, ILogger<MeasurementChannel> logger)
        : this(options?.Value.ChannelCapacity ?? throw new ArgumentNullException(nameof(options)), logger)
    {
    }

    /// <summary>Create the channel with an explicit capacity.</summary>
    public MeasurementChannel(int capacity, ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
        Capacity = capacity;
        Channel = System.Threading.Channels.Channel.CreateBounded<Measurement>(
            new BoundedChannelOptions(capacity)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleReader = true,
                SingleWriter = false,
            },
            OnItemDropped);
    }

    /// <summary>Underlying channel.</summary>
    public Channel<Measurement> Channel { get; }

    /// <summary>Producer side.</summary>
    public ChannelWriter<Measurement> Writer => Channel.Writer;

    /// <summary>Consumer side.</summary>
    public ChannelReader<Measurement> Reader => Channel.Reader;

    /// <summary>Configured capacity.</summary>
    public int Capacity { get; }

    /// <summary>Measurements currently waiting for the consumer.</summary>
    public int Depth => Channel.Reader.Count;

    /// <summary>Total measurements dropped since start.</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    private void OnItemDropped(Measurement dropped)
    {
        var total = Interlocked.Increment(ref _dropped);
        GatewayTelemetry.MeasurementsDropped.Add(1, new KeyValuePair<string, object?>("device", dropped.Device));
        if (total == 1 || total % 1000 == 0)
        {
            LogDropped(_logger, total, dropped.Device);
        }
    }

    [LoggerMessage(EventId = 1100, Level = LogLevel.Warning, Message = "Measurement channel full: dropped oldest measurement (device {Device}); {Total} dropped so far")]
    private static partial void LogDropped(ILogger logger, long total, string device);
}
