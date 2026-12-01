using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using ShopFloorQc.Gateway;
using ShopFloorQc.ModbusSimulator;

namespace ShopFloorQc.Gateway.IntegrationTests;

/// <summary>#4 reconnect and backoff against a simulator that drops connections or goes offline; #5 health over real polling.</summary>
public class ReconnectSimulatorTests
{
    // Overall liveness guard per test, not a threshold: on Windows every refused connect to an offline device takes ~2 s.
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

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
        // Polling cadence, backoff and staleness run on a stepped fake clock; socket I/O is real. "Past StaleAfterMs" is
        // an exact simulated time, not a sleep that a stalled runner can overshoot for the stable device too (issue #44).
        const int Pollers = 2;
        await using var simA = SimulatedDevice.StartOnFreeLoopbackPort();
        await using var simB = SimulatedDevice.StartOnFreeLoopbackPort();
        simA.SetValue(0, 1.11);
        simB.SetValue(0, 2.22);
        var options = new GatewayOptions { ChannelCapacity = 10_000 };
        options.Devices.Add(Device(simA, "stable"));
        options.Devices.Add(Device(simB, "flaky"));
        using var time = new SteppedTimeProvider();
        var channel = new MeasurementChannel(options.ChannelCapacity);
        var tracker = new DeviceStatusTracker(time);
        var health = new DeviceHealthCheck(Options.Create(options), tracker, time);
        // Readers without a wall-clock timeout: the offline device fails by refusal (immediately on Linux, after ~2 s
        // on Windows) and a slow round trip of the stable device must not count as a failure.
        var readers = new FluentModbusRegisterReaderFactory(new FakeTimeProvider());
        using var service = new PollingService(Options.Create(options), readers, channel, time, NullLoggerFactory.Instance, tracker);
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
        DeviceStatusSnapshot Flaky() => tracker.For("flaky").Snapshot();
        DeviceStatusSnapshot Stable() => tracker.For("stable").Snapshot();

        await service.StartAsync(cts.Token);
        try
        {
            await time.StepUntilAsync(() => Flaky().State == DeviceConnectionState.Connected && Stable().State == DeviceConnectionState.Connected, Pollers, "both connected");

            await simB.GoOfflineAsync();
            await time.StepUntilAsync(() => Flaky().ConsecutiveFailures >= 3, Pollers, "3 consecutive failures");
            Assert.Equal(DeviceConnectionState.Failing, Flaky().State);
            Assert.Equal(DeviceConnectionState.Connected, Stable().State); // fault isolation

            var staleAfter = options.Devices[1].EffectiveStaleAfter; // 400 ms
            await time.StepUntilAsync(() => time.GetUtcNow() - Flaky().LastFreshUpdate > staleAfter, Pollers, "flaky past StaleAfterMs");
            Assert.True(time.GetUtcNow() - Stable().LastFreshUpdate <= TimeSpan.FromMilliseconds(50), "the stable device polls every 50 ms of simulated time");
            var degraded = await health.CheckHealthAsync(new HealthCheckContext());
            Assert.Equal(HealthStatus.Degraded, degraded.Status);
            Assert.Contains("flaky (failing)", degraded.Description, StringComparison.Ordinal);

            simB.SetValue(0, 3.33);
            simB.GoOnline();
            await time.StepUntilAsync(() => Flaky().Recoveries >= 1, Pollers, "flaky recovered");
            Assert.Equal<DateTimeOffset?>(time.GetUtcNow(), Flaky().LastFreshUpdate);
            Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync(new HealthCheckContext())).Status);
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
            await cts.CancelAsync();
            await drain;
        }

        var flaky = Flaky();
        Assert.True(flaky.Failures >= 3);
        Assert.Equal(0, flaky.ConsecutiveFailures);
        Assert.Equal(0, Stable().Failures);
    }

    [Fact]
    public async Task DroppedConnection_ReaderReconnects_AndReadsCurrentValue()
    {
        await using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
        sim.SetValue(0, 4.2);
        var device = Device(sim, "drop");
        var channel = new MeasurementChannel(1000);
        using var reader = TestReaders.WithoutWallClockTimeout(device); // a dropped connection fails at once; no timeout needed
        var status = new DeviceStatusTracker(TimeProvider.System).For(device.Name);
        var poller = new DevicePoller(device, reader, channel.Writer, TimeProvider.System, NullLogger.Instance, status);
        using var cts = new CancellationTokenSource(Timeout);
        var run = poller.RunAsync(cts.Token);

        Assert.Equal(4.2, await NextValue(channel, "drop", cts.Token), 6);
        for (var i = 0; i < 3; i++)
        {
            // Write the new value only after the drop, so that reading it proves a read over a new connection (a value
            // written before the drop could still be read over the old connection, just before it is closed).
            await sim.DropConnectionsAsync();
            sim.SetValue(0, 5.0 + i);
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

        // Each attempt is a real connect: refused at once on Linux, but on Windows a refused loopback connect takes
        // ~2 s (SYN retries), so there the 200 ms connect timeout ends it. The waits between attempts run on a stepped
        // fake clock, so the attempt count per simulated time does not depend on how long the attempts take (issue #44).
        using var time = new SteppedTimeProvider();
        using var reader = new FluentModbusRegisterReader(device);
        var status = new DeviceStatusTracker(time).For(device.Name);
        var poller = new DevicePoller(device, reader, new MeasurementChannel(10).Writer, time, NullLogger.Instance, status);
        using var cts = new CancellationTokenSource(Timeout);
        var run = poller.RunAsync(cts.Token);

        var waits = new List<double>();
        var simulated = TimeSpan.Zero;
        while (simulated < TimeSpan.FromMilliseconds(1500))
        {
            // After every failed attempt the poller parks on exactly one timer: its backoff delay.
            await time.WaitForPendingAsync(1, $"backoff after attempt {waits.Count + 1}");
            Assert.Equal(waits.Count + 1, status.Snapshot().Failures); // one attempt per wait, never more
            var step = time.AdvanceToNextDue();
            waits.Add(step.TotalMilliseconds);
            simulated += step;
        }

        await cts.CancelAsync();
        await run;

        // Without backoff: 1500 / 20 = 75 attempts. With 20, 40, 80, 160 (cap), 160, ... ms: 12 attempts in 1.58 s.
        Assert.Equal(new double[] { 20, 40, 80, 160, 160, 160, 160, 160, 160, 160, 160, 160 }, waits);
        Assert.InRange(status.Snapshot().Failures, 12, 13); // the 13th attempt starts at 1580 ms and may finish before the cancel
        Assert.Equal(DeviceConnectionState.Failing, status.Snapshot().State);
    }
}
