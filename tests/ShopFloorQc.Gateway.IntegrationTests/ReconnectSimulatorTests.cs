using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ShopFloorQc.Gateway;
using ShopFloorQc.ModbusSimulator;

namespace ShopFloorQc.Gateway.IntegrationTests;

/// <summary>#4 reconnect and backoff against a simulator that drops connections or goes offline; #5 health over real polling.</summary>
public class ReconnectSimulatorTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    private static DeviceOptions Device(SimulatedDevice sim, string name) => new()
    {
        Name = name,
        Host = sim.Endpoint.Address.ToString(),
        Port = sim.Endpoint.Port,
        StartAddress = 0,
        RegisterCount = 1,
        Scale = 1.0 / SimulatedDevice.ScaleFactor,
        PollIntervalMs = 50,
        MaxBackoffMs = 200,
        TimeoutMs = 500,
        StaleAfterMs = 400,
    };

    private static async Task WaitUntil(Func<bool> condition, string what, CancellationToken token)
    {
        while (!condition())
        {
            if (token.IsCancellationRequested)
            {
                Assert.Fail($"Timed out waiting for: {what}");
            }

            await Task.Delay(20, CancellationToken.None);
        }
    }

    private static async Task<double> NextValue(MeasurementChannel channel, string device, CancellationToken token)
    {
        while (true)
        {
            var m = await channel.Reader.ReadAsync(token);
            if (m.Device == device)
            {
                return m.Value;
            }
        }
    }

    [Fact]
    public async Task DeviceGoesOffline_PollerBacksOff_HealthDegrades_ThenRecoversWhenBackOnline()
    {
        using var simA = SimulatedDevice.StartOnFreeLoopbackPort();
        using var simB = SimulatedDevice.StartOnFreeLoopbackPort();
        simA.SetValue(0, 1.11);
        simB.SetValue(0, 2.22);
        var options = new GatewayOptions { ChannelCapacity = 10_000 };
        options.Devices.Add(Device(simA, "stable"));
        options.Devices.Add(Device(simB, "flaky"));
        var channel = new MeasurementChannel(options.ChannelCapacity);
        var tracker = new DeviceStatusTracker(TimeProvider.System);
        var health = new DeviceHealthCheck(Options.Create(options), tracker, TimeProvider.System);
        using var service = new PollingService(Options.Create(options), new FluentModbusRegisterReaderFactory(), channel, TimeProvider.System, NullLoggerFactory.Instance, tracker);
        using var cts = new CancellationTokenSource(Timeout);
        var drain = Task.Run(async () =>
        {
            try
            {
                while (await channel.Reader.WaitToReadAsync(cts.Token))
                {
                    while (channel.Reader.TryRead(out _))
                    {
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        });

        await service.StartAsync(cts.Token);
        try
        {
            await WaitUntil(() => tracker.For("flaky").Snapshot().State == DeviceConnectionState.Connected, "flaky connected", cts.Token);

            simB.GoOffline();
            await WaitUntil(() => tracker.For("flaky").Snapshot().ConsecutiveFailures >= 3, "3 consecutive failures", cts.Token);
            Assert.Equal(DeviceConnectionState.Failing, tracker.For("flaky").Snapshot().State);
            Assert.Equal(DeviceConnectionState.Connected, tracker.For("stable").Snapshot().State); // fault isolation

            await Task.Delay(500, CancellationToken.None); // past StaleAfterMs (400 ms)
            var degraded = await health.CheckHealthAsync(new HealthCheckContext());
            Assert.Equal(HealthStatus.Degraded, degraded.Status);
            Assert.Contains("flaky (failing)", degraded.Description, StringComparison.Ordinal);

            simB.SetValue(0, 3.33);
            simB.GoOnline();
            await WaitUntil(() => tracker.For("flaky").Snapshot().Recoveries >= 1, "flaky recovered", cts.Token);
            await WaitUntil(() => DateTimeOffset.UtcNow - tracker.For("flaky").Snapshot().LastFreshUpdate < TimeSpan.FromMilliseconds(300), "fresh data", cts.Token);
            Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync(new HealthCheckContext())).Status);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            await cts.CancelAsync();
            await drain;
        }

        var flaky = tracker.For("flaky").Snapshot();
        Assert.True(flaky.Failures >= 3);
        Assert.Equal(0, flaky.ConsecutiveFailures);
        Assert.Equal(0, tracker.For("stable").Snapshot().Failures);
    }

    [Fact]
    public async Task DroppedConnection_ReaderReconnects_AndReadsCurrentValue()
    {
        using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
        sim.SetValue(0, 4.2);
        var device = Device(sim, "drop");
        var channel = new MeasurementChannel(1000);
        using var reader = new FluentModbusRegisterReader(device);
        var status = new DeviceStatusTracker(TimeProvider.System).For(device.Name);
        var poller = new DevicePoller(device, reader, channel.Writer, TimeProvider.System, NullLogger.Instance, status);
        using var cts = new CancellationTokenSource(Timeout);
        var run = poller.RunAsync(cts.Token);

        Assert.Equal(4.2, await NextValue(channel, "drop", cts.Token), 6);
        for (var i = 0; i < 3; i++)
        {
            sim.SetValue(0, 5.0 + i);
            sim.DropConnections();
            double value;
            do
            {
                value = await NextValue(channel, "drop", cts.Token);
            }
            while (Math.Abs(value - (5.0 + i)) > 1e-9);
        }

        await cts.CancelAsync();
        await run;
        Assert.Equal(3, sim.Disconnects);
        Assert.Equal(DeviceConnectionState.Connected, status.Snapshot().State);
    }

    [Fact]
    public async Task DeviceNeverAvailable_BackoffCapsAttemptRate()
    {
        var device = new DeviceOptions
        {
            Name = "absent",
            Host = "127.0.0.1",
            Port = SimulatedDevice.GetFreeTcpPort(), // nothing listens
            RegisterCount = 1,
            PollIntervalMs = 20,
            MaxBackoffMs = 160,
            TimeoutMs = 200,
        };
        using var reader = new FluentModbusRegisterReader(device);
        var status = new DeviceStatusTracker(TimeProvider.System).For(device.Name);
        var poller = new DevicePoller(device, reader, new MeasurementChannel(10).Writer, TimeProvider.System, NullLogger.Instance, status);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));

        await poller.RunAsync(cts.Token);

        // Without backoff: ~1500 / 20 = 75 attempts. With 20, 40, 80, 160, 160, ... ms waits: at most ~12.
        // Only the upper bound is asserted: a refused connect returns at once on Linux but takes until the
        // 200 ms timeout (or longer) on Windows, so the lower bound is OS-dependent. The exact backoff
        // sequence is asserted deterministically in BackoffAndStatusTests with FakeTimeProvider.
        var attempts = status.Snapshot().Failures;
        Assert.InRange(attempts, 1, 14);
        Assert.Equal(DeviceConnectionState.Failing, status.Snapshot().State);
    }
}
