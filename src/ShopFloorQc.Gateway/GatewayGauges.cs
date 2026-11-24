using System.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;

namespace ShopFloorQc.Gateway;

/// <summary>
/// Observable gauges over live gateway state (channel depth, connected devices). Created from the host's
/// <see cref="IMeterFactory"/> so the meter lives and dies with the container. Registered as a hosted service only
/// so it is instantiated at start-up; it does no work of its own.
/// </summary>
public sealed class GatewayGauges : IHostedService, IDisposable
{
    private readonly Meter _meter;

    /// <summary>Create the gauges.</summary>
    public GatewayGauges(IMeterFactory meterFactory, MeasurementChannel channel, DeviceStatusTracker tracker)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);
        ArgumentNullException.ThrowIfNull(channel);
        ArgumentNullException.ThrowIfNull(tracker);
        _meter = meterFactory.Create(GatewayTelemetry.MeterName);
        _meter.CreateObservableGauge(GatewayTelemetry.ChannelDepthGauge, () => channel.Depth, unit: "{measurement}", description: "Measurements waiting in the channel");
        _meter.CreateObservableGauge(
            GatewayTelemetry.DevicesConnectedGauge,
            () => tracker.Snapshot().Count(s => s.State == DeviceConnectionState.Connected),
            unit: "{device}",
            description: "Devices whose last poll succeeded");
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public void Dispose() => _meter.Dispose();
}
