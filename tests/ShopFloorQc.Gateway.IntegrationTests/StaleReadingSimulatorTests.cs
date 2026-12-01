using Microsoft.Extensions.Logging.Abstractions;
using ShopFloorQc.Gateway;
using ShopFloorQc.ModbusSimulator;
using ShopFloorQc.Spc;

namespace ShopFloorQc.Gateway.IntegrationTests;

/// <summary>Issue #30: polling faster than the device refreshes must not feed repeated readings to SPC.</summary>
public class StaleReadingSimulatorTests
{
    private const int PollsPerUpdate = 4;
    private const int Updates = 30;

    private static DeviceOptions Device(SimulatedDevice sim, int? counterAddress) => new()
    {
        Name = "gauge-01",
        Host = sim.Endpoint.Address.ToString(),
        Port = sim.Endpoint.Port,
        StartAddress = 0,
        RegisterCount = 2, // HR0 = update counter, HR1 = measurement
        Scale = 1.0 / SimulatedDevice.ScaleFactor,
        UpdateCounterAddress = counterAddress,
    };

    /// <summary>Simulate a device that refreshes once per <see cref="PollsPerUpdate"/> polls; return what reached the channel.</summary>
    private static async Task<List<double>> PollOversampled(int? counterAddress)
    {
        await using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
        var device = Device(sim, counterAddress);
        var channel = new MeasurementChannel(10_000);
        using var reader = TestReaders.WithoutWallClockTimeout(device);
        var poller = new DevicePoller(device, reader, channel.Writer, TimeProvider.System, NullLogger.Instance);
        var generator = new MeasurementGenerator(nominal: 25.0, sigma: 0.05, seed: 3);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        for (var u = 0; u < Updates; u++)
        {
            sim.PublishUpdate(counterAddress: 0, firstValueAddress: 1, new[] { generator.Next() });
            for (var p = 0; p < PollsPerUpdate; p++)
            {
                await poller.PollOnceAsync(cts.Token);
            }
        }

        var values = new List<double>();
        while (channel.Reader.TryRead(out var m))
        {
            if (m.Address == 1)
            {
                values.Add(m.Value);
            }
        }

        return values;
    }

    [Fact]
    public async Task WithUpdateCounter_EachDeviceUpdateIsPublishedExactlyOnce()
    {
        var values = await PollOversampled(counterAddress: 0);

        Assert.Equal(Updates, values.Count);
    }

    [Fact]
    public async Task WithoutUpdateCounter_RepeatsDeflateSigma_CounterRestoresIt()
    {
        var oversampled = await PollOversampled(counterAddress: null);
        var deduplicated = await PollOversampled(counterAddress: 0);

        Assert.Equal(Updates * PollsPerUpdate, oversampled.Count);

        var deflated = IndividualsChart.Compute(oversampled).Sigma;
        var correct = IndividualsChart.Compute(deduplicated).Sigma;

        // 3 of every 4 moving ranges are zero without the counter, so MR-bar sigma collapses to ~1/4.
        Assert.True(deflated < correct * 0.4, $"expected deflated sigma, got {deflated} vs {correct}");
        Assert.InRange(correct, 0.02, 0.10); // process sigma is 0.05
    }
}
