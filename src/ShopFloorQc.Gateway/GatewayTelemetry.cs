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
}
