using System.Threading.Channels;
using Microsoft.Extensions.Options;

namespace ShopFloorQc.Gateway;

/// <summary>Bounded multi-producer / single-consumer channel between device pollers and consumers.</summary>
public sealed class MeasurementChannel
{
    /// <summary>Create the channel with the configured capacity.</summary>
    public MeasurementChannel(IOptions<GatewayOptions> options)
        : this(options?.Value.ChannelCapacity ?? throw new ArgumentNullException(nameof(options)))
    {
    }

    /// <summary>Create the channel with an explicit capacity.</summary>
    public MeasurementChannel(int capacity)
    {
        Channel = System.Threading.Channels.Channel.CreateBounded<Measurement>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    /// <summary>Underlying channel.</summary>
    public Channel<Measurement> Channel { get; }

    /// <summary>Producer side.</summary>
    public ChannelWriter<Measurement> Writer => Channel.Writer;

    /// <summary>Consumer side.</summary>
    public ChannelReader<Measurement> Reader => Channel.Reader;
}
