using System.Diagnostics.Metrics;

namespace ShopFloorQc.Gateway;

/// <summary>Process-wide meter and instruments for the gateway (OpenTelemetry-compatible names).</summary>
public static class GatewayTelemetry
{
    /// <summary>Meter name for gateway metrics.</summary>
    public const string MeterName = "ShopFloorQc.Gateway";

    internal static readonly Meter Meter = new(MeterName);

    internal static readonly Counter<long> MeasurementsDropped =
        Meter.CreateCounter<long>("shopfloorqc.gateway.measurements.dropped", unit: "{measurement}", description: "Measurements dropped because the channel was full");

    internal static readonly Counter<long> StalePollsSkipped =
        Meter.CreateCounter<long>("shopfloorqc.gateway.polls.stale_skipped", unit: "{poll}", description: "Polls skipped because the device update counter had not changed");

    internal static readonly Counter<long> DeviceUpdatesMissed =
        Meter.CreateCounter<long>("shopfloorqc.gateway.device.updates_missed", unit: "{update}", description: "Device updates never observed because the counter advanced by more than one between polls");

    internal static readonly Histogram<double> PollDuration =
        Meter.CreateHistogram<double>("shopfloorqc.gateway.poll.duration", unit: "s", description: "Duration of one device poll (all read requests), tagged by outcome ok/stale/error");

    internal static readonly Counter<long> PollErrors =
        Meter.CreateCounter<long>("shopfloorqc.gateway.poll.errors", unit: "{poll}", description: "Failed device polls, tagged by error.type");

    internal static readonly Counter<long> InvalidValues =
        Meter.CreateCounter<long>("shopfloorqc.gateway.measurements.invalid", unit: "{measurement}", description: "Decoded values dropped because they were NaN or infinity");

    internal static readonly Counter<long> ImplausibleValues =
        Meter.CreateCounter<long>("shopfloorqc.gateway.measurements.implausible", unit: "{measurement}", description: "Finite values dropped outside configured plausibility bounds");

    internal static readonly Counter<long> PersistenceDropped =
        Meter.CreateCounter<long>("shopfloorqc.gateway.persistence.dropped", unit: "{record}", description: "Records not persisted (queue full or all write attempts failed)");

    internal static readonly Counter<long> PersistenceWriteErrors =
        Meter.CreateCounter<long>("shopfloorqc.gateway.persistence.write_errors", unit: "{attempt}", description: "Failed store write attempts, tagged by error.type");

    /// <summary>Name of the channel depth gauge.</summary>
    public const string ChannelDepthGauge = "shopfloorqc.gateway.channel.depth";

    /// <summary>Name of the connected devices gauge.</summary>
    public const string DevicesConnectedGauge = "shopfloorqc.gateway.devices.connected";
}
