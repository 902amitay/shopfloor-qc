using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using ShopFloorQc.Gateway;
using ShopFloorQc.ModbusSimulator;
using System.Net;
using System.Net.Sockets;
using ShopFloorQc.Spc;

namespace ShopFloorQc.Gateway.IntegrationTests;

public class GatewaySimulatorTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    private static DeviceOptions DeviceFor(SimulatedDevice sim, string name, int registers = 3) => new()
    {
        Name = name,
        Host = sim.Endpoint.Address.ToString(),
        Port = sim.Endpoint.Port,
        StartAddress = 0,
        RegisterCount = registers,
        Scale = 1.0 / SimulatedDevice.ScaleFactor,
        PollIntervalMs = 50,
    };

    [Fact]
    public async Task Poller_ReadsScaledHoldingRegistersFromSimulator()
    {
        await using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
        sim.SetValue(0, 25.01);
        sim.SetValue(1, -3.5);
        sim.SetValue(2, 99.99);

        var device = DeviceFor(sim, "press-01");
        var channel = new MeasurementChannel(100);
        using var reader = TestReaders.WithoutWallClockTimeout(device);
        var poller = new DevicePoller(device, reader, channel.Writer, TimeProvider.System, NullLogger.Instance);

        using var cts = new CancellationTokenSource(Timeout);
        await poller.PollOnceAsync(cts.Token);

        var values = new List<Measurement>();
        while (channel.Reader.TryRead(out var m))
        {
            values.Add(m);
        }

        Assert.Equal(3, values.Count);
        Assert.All(values, m => Assert.Equal("press-01", m.Device));
        Assert.Equal(new[] { 0, 1, 2 }, values.Select(m => m.Address));
        Assert.Equal(25.01, values[0].Value, 6);
        Assert.Equal(-3.5, values[1].Value, 6);
        Assert.Equal(99.99, values[2].Value, 6);
    }

    [Fact]
    public async Task PollingService_PollsMultipleDevicesConcurrently_AndIsolatesFaultyDevice()
    {
        await using var simA = SimulatedDevice.StartOnFreeLoopbackPort();
        await using var simB = SimulatedDevice.StartOnFreeLoopbackPort();
        simA.SetValue(0, 1.23);
        simB.SetValue(0, 4.56);

        var options = new GatewayOptions { ChannelCapacity = 1000 };
        options.Devices.Add(DeviceFor(simA, "dev-a", registers: 1));
        options.Devices.Add(DeviceFor(simB, "dev-b", registers: 1));
        // Nothing listens on port 1 on loopback: this device must fail without affecting the others.
        options.Devices.Add(new DeviceOptions { Name = "dev-dead", Host = "127.0.0.1", Port = 1, PollIntervalMs = 50 });

        var channel = new MeasurementChannel(options.ChannelCapacity);
        using var service = new PollingService(Options.Create(options), new FluentModbusRegisterReaderFactory(new FakeTimeProvider()), channel, TimeProvider.System, NullLoggerFactory.Instance);

        using var cts = new CancellationTokenSource(Timeout);
        await service.StartAsync(cts.Token);

        var seen = new Dictionary<string, double>();
        try
        {
            while (seen.Count < 2)
            {
                var m = await channel.Reader.ReadAsync(cts.Token);
                seen[m.Device] = m.Value;
            }
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }

        Assert.Equal(1.23, seen["dev-a"], 6);
        Assert.Equal(4.56, seen["dev-b"], 6);
        Assert.DoesNotContain("dev-dead", seen.Keys);
    }

    [Fact]
    public async Task EndToEnd_SimulatedShift_TriggersSpcRule1()
    {
        await using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
        var device = DeviceFor(sim, "lathe-07", registers: 1);
        var channel = new MeasurementChannel(100);
        using var reader = TestReaders.WithoutWallClockTimeout(device);
        var poller = new DevicePoller(device, reader, channel.Writer, TimeProvider.System, NullLogger.Instance);
        var monitor = new SpcMonitorService(channel, Options.Create(new GatewayOptions { SpcBaselineSize = 20 }), NullLogger<SpcMonitorService>.Instance);
        var generator = new MeasurementGenerator(nominal: 25.0, sigma: 0.05, seed: 7);

        using var cts = new CancellationTokenSource(Timeout);
        var violations = new List<RuleViolation>();
        for (var i = 0; i < 21; i++)
        {
            sim.SetValue(0, i == 20 ? 26.0 : generator.Next()); // 20 in-control samples, then a gross shift
            await poller.PollOnceAsync(cts.Token);
            var m = await channel.Reader.ReadAsync(cts.Token);
            violations.AddRange(monitor.Process(m).Select(v => v with { Index = i }));
        }

        Assert.Contains(violations, v => v.Rule == WesternElectricRule.Rule1BeyondThreeSigma && v.Index == 20);
    }

    [Fact]
    public async Task EndToEnd_SustainedShiftAfterBaseline_IsFlaggedOnEveryReading()
    {
        await using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
        var device = DeviceFor(sim, "mill-02", registers: 1);
        var channel = new MeasurementChannel(100);
        using var reader = TestReaders.WithoutWallClockTimeout(device);
        var poller = new DevicePoller(device, reader, channel.Writer, TimeProvider.System, NullLogger.Instance);
        var monitor = new SpcMonitorService(channel, Options.Create(new GatewayOptions { SpcBaselineSize = 10 }), NullLogger<SpcMonitorService>.Instance);
        var generator = new MeasurementGenerator(nominal: 25.0, sigma: 0.05, seed: 11);

        using var cts = new CancellationTokenSource(Timeout);
        var flagged = new List<int>();
        for (var i = 0; i < 25; i++)
        {
            if (i == 10)
            {
                generator.Shift = 1.0; // 20 sigma shift that persists
            }

            sim.SetValue(0, generator.Next());
            await poller.PollOnceAsync(cts.Token);
            var m = await channel.Reader.ReadAsync(cts.Token);
            flagged.AddRange(monitor.Process(m).Where(v => v.Rule == WesternElectricRule.Rule1BeyondThreeSigma).Select(_ => i));
        }

        Assert.Equal(Enumerable.Range(10, 15), flagged);
    }

    [Fact]
    public async Task Reader_ReconnectsWhenDeviceComesBack()
    {
        var port = SimulatedDevice.GetFreeTcpPort();
        var device = new DeviceOptions { Name = "late", Host = "127.0.0.1", Port = port, RegisterCount = 1 };
        using var reader = TestReaders.WithoutWallClockTimeout(device); // the first read fails by refusal, not by timeout
        using var cts = new CancellationTokenSource(Timeout);

        await Assert.ThrowsAnyAsync<Exception>(() => reader.ReadRegistersAsync(RegisterArea.Holding, 0, 1, cts.Token));

        await using var sim = new SimulatedDevice(new IPEndPoint(IPAddress.Loopback, port));
        sim.SetValue(0, 12.34);
        var raw = await reader.ReadRegistersAsync(RegisterArea.Holding, 0, 1, cts.Token);
        Assert.Equal(new ushort[] { 1234 }, raw);
    }

    [Fact]
    public async Task Reader_HostWithNoAddresses_ThrowsDescriptiveError()
    {
        var device = new DeviceOptions { Name = "ghost", Host = "nowhere.invalid", Port = 502 };
        using var reader = new FluentModbusRegisterReader(device, (_, _) => Task.FromResult(Array.Empty<IPAddress>()));

        var ex = await Assert.ThrowsAsync<IOException>(() => reader.ReadRegistersAsync(RegisterArea.Holding, 0, 1, CancellationToken.None));
        Assert.Contains("did not resolve to any address", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reader_Timeout_IsMeasuredOnItsTimeProvider()
    {
        // A device that accepts the connection and the request but never answers.
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var time = new FakeTimeProvider();
        var device = new DeviceOptions { Name = "silent", Host = "127.0.0.1", Port = port, RegisterCount = 1, TimeoutMs = 300 };
        using var reader = new FluentModbusRegisterReader(device, time);
        using var cts = new CancellationTokenSource(Timeout);

        var read = reader.ReadRegistersAsync(RegisterArea.Holding, 0, 1, cts.Token);
        using var server = await listener.AcceptTcpClientAsync(cts.Token);
        var request = new byte[12]; // MBAP header (7) + FC03 PDU (5)
        await server.GetStream().ReadExactlyAsync(request, cts.Token);

        // The request is on the wire and unanswered: only the reader's clock decides when it times out. The real-time
        // waits below can only give a wrong (wall-clock or early) timeout the chance to show; they cannot fail a correct
        // reader, however slow the machine is.
        await Task.WhenAny(read, Task.Delay(2 * device.TimeoutMs, cts.Token));
        Assert.False(read.IsCompleted, "timed out on the wall clock");
        time.Advance(TimeSpan.FromMilliseconds(device.TimeoutMs - 1));
        await Task.WhenAny(read, Task.Delay(200, cts.Token));
        Assert.False(read.IsCompleted, "timed out before TimeoutMs of the reader's clock");
        time.Advance(TimeSpan.FromMilliseconds(1));
        var ex = await Assert.ThrowsAsync<TimeoutException>(() => read.WaitAsync(cts.Token));
        Assert.Contains("did not respond within 300 ms", ex.Message, StringComparison.Ordinal);
    }
}
