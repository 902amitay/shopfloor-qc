using System.Diagnostics.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using ShopFloorQc.Gateway;

namespace ShopFloorQc.Gateway.Tests;

public class HealthAndMetricsTests
{
    private static GatewayOptions TwoDevices()
    {
        var o = new GatewayOptions();
        o.Devices.Add(new DeviceOptions { Name = "a", PollIntervalMs = 1000 });
        o.Devices.Add(new DeviceOptions { Name = "b", PollIntervalMs = 1000, StaleAfterMs = 2000 });
        return o;
    }

    private static Task<HealthCheckResult> Check(IHealthCheck check) => check.CheckHealthAsync(new HealthCheckContext());

    [Fact]
    public void EffectiveStaleAfter_DefaultsToFivePollsOrTenSeconds()
    {
        Assert.Equal(TimeSpan.FromSeconds(10), new DeviceOptions { PollIntervalMs = 1000 }.EffectiveStaleAfter);
        Assert.Equal(TimeSpan.FromSeconds(15), new DeviceOptions { PollIntervalMs = 3000 }.EffectiveStaleAfter);
        Assert.Equal(TimeSpan.FromSeconds(2), new DeviceOptions { StaleAfterMs = 2000 }.EffectiveStaleAfter);
    }

    [Fact]
    public async Task DeviceHealth_GraceThenUnhealthy_DegradedWhenSomeFresh_HealthyWhenAllFresh()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var tracker = new DeviceStatusTracker(time);
        var check = new DeviceHealthCheck(Options.Create(TwoDevices()), tracker, time);

        Assert.Equal(HealthStatus.Healthy, (await Check(check)).Status); // start-up grace

        time.Advance(TimeSpan.FromSeconds(11)); // past both thresholds, nothing received
        var none = await Check(check);
        Assert.Equal(HealthStatus.Unhealthy, none.Status);
        Assert.Contains("a (no response)", none.Description, StringComparison.Ordinal);

        tracker.For("a").RecordSuccess(time.GetUtcNow(), fresh: true, TimeSpan.Zero);
        tracker.For("b").RecordFailure(time.GetUtcNow(), new IOException("refused"));
        var some = await Check(check);
        Assert.Equal(HealthStatus.Degraded, some.Status);
        Assert.Contains("b (failing)", some.Description, StringComparison.Ordinal);

        tracker.For("b").RecordSuccess(time.GetUtcNow(), fresh: true, TimeSpan.Zero);
        Assert.Equal(HealthStatus.Healthy, (await Check(check)).Status);

        // b's 2 s threshold expires first; a stale-only poll (frozen counter) does not refresh it.
        time.Advance(TimeSpan.FromSeconds(3));
        tracker.For("a").RecordSuccess(time.GetUtcNow(), fresh: true, TimeSpan.Zero);
        tracker.For("b").RecordSuccess(time.GetUtcNow(), fresh: false, TimeSpan.Zero);
        var stale = await Check(check);
        Assert.Equal(HealthStatus.Degraded, stale.Status);
        Assert.Contains("b (stale)", stale.Description, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChannelHealth_DegradedWhenNearlyFullOrDropping()
    {
        var channel = new MeasurementChannel(10);
        var check = new ChannelHealthCheck(channel);
        var m = new Measurement("d", "c", RegisterArea.Holding, 0, 1, DateTimeOffset.UnixEpoch);

        Assert.Equal(HealthStatus.Healthy, (await Check(check)).Status);
        for (var i = 0; i < 8; i++)
        {
            channel.Writer.TryWrite(m);
        }

        Assert.Equal(HealthStatus.Degraded, (await Check(check)).Status); // 8/10 = 80 %

        for (var i = 0; i < 5; i++)
        {
            channel.Writer.TryWrite(m); // 3 drops
        }

        while (channel.Reader.TryRead(out _))
        {
        }

        var dropped = await Check(check);
        Assert.Equal(HealthStatus.Degraded, dropped.Status);
        Assert.Equal(3L, dropped.Data["droppedSinceLastCheck"]);
        Assert.Equal(HealthStatus.Healthy, (await Check(check)).Status); // no new drops, empty
    }

    [Fact]
    public async Task HealthStatusLogger_PublishesOnlyStatusChanges()
    {
        var publisher = new HealthStatusLogger(NullLogger<HealthStatusLogger>.Instance);
        HealthReport Report(HealthStatus s) => new(new Dictionary<string, HealthReportEntry> { ["x"] = new(s, "d", TimeSpan.Zero, null, null) }, TimeSpan.Zero);

        await publisher.PublishAsync(Report(HealthStatus.Healthy), CancellationToken.None);
        Assert.Equal(HealthStatus.Healthy, publisher.LastStatus);
        await publisher.PublishAsync(Report(HealthStatus.Degraded), CancellationToken.None);
        Assert.Equal(HealthStatus.Degraded, publisher.LastStatus);
    }

    [Fact]
    public async Task Poll_RecordsDurationAndErrorMetrics()
    {
        var durations = new List<(double Value, string Outcome)>();
        long errors = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == GatewayTelemetry.MeterName)
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        static string? Tag(ReadOnlySpan<KeyValuePair<string, object?>> tags, string key)
        {
            foreach (var t in tags)
            {
                if (t.Key == key)
                {
                    return t.Value as string;
                }
            }

            return null;
        }

        listener.SetMeasurementEventCallback<double>((i, v, tags, _) =>
        {
            if (i.Name == "shopfloorqc.gateway.poll.duration" && Tag(tags, "device") == "metrics-dev")
            {
                lock (durations)
                {
                    durations.Add((v, Tag(tags, "outcome")!));
                }
            }
        });
        listener.SetMeasurementEventCallback<long>((i, v, tags, _) =>
        {
            if (i.Name == "shopfloorqc.gateway.poll.errors" && Tag(tags, "device") == "metrics-dev" && Tag(tags, "error.type") == nameof(IOException))
            {
                Interlocked.Add(ref errors, v);
            }
        });
        listener.Start();

        var device = new DeviceOptions { Name = "metrics-dev", RegisterCount = 1 };
        var ok = new DevicePoller(device, new FixedReader(), new MeasurementChannel(10).Writer, TimeProvider.System, NullLogger.Instance);
        var bad = new DevicePoller(device, new FixedReader(fail: true), new MeasurementChannel(10).Writer, TimeProvider.System, NullLogger.Instance);
        await ok.PollOnceAsync(CancellationToken.None);
        await Assert.ThrowsAsync<IOException>(() => bad.PollOnceAsync(CancellationToken.None));

        Assert.Equal(new[] { "ok", "error" }, durations.Select(d => d.Outcome));
        Assert.All(durations, d => Assert.True(d.Value >= 0));
        Assert.Equal(1, Interlocked.Read(ref errors));
    }

    [Fact]
    public async Task Poll_DropsNonFiniteFloat()
    {
        var device = new DeviceOptions { Name = "nan" };
        device.Registers.Add(new RegisterMapOptions { Characteristic = "f", DataType = RegisterDataType.Float32 });
        device.Registers.Add(new RegisterMapOptions { Characteristic = "i", Address = 2 });
        var channel = new MeasurementChannel(10);
        var nanBits = BitConverter.SingleToInt32Bits(float.NaN);
        var poller = new DevicePoller(device, new FixedReader(words: new[] { (ushort)(nanBits >> 16), (ushort)nanBits, (ushort)7 }), channel.Writer, TimeProvider.System, NullLogger.Instance);

        Assert.True(await poller.PollOnceAsync(CancellationToken.None));

        Assert.True(channel.Reader.TryRead(out var only));
        Assert.Equal("i", only.Characteristic);
        Assert.False(channel.Reader.TryRead(out _));
        Assert.Equal(1, poller.InvalidValues);
    }

    [Fact]
    public async Task Gauges_ReportChannelDepthAndConnectedDevices()
    {
        using var provider = new ServiceCollection().AddMetrics().BuildServiceProvider();
        var channel = new MeasurementChannel(10);
        var tracker = new DeviceStatusTracker(TimeProvider.System);
        using var gauges = new GatewayGauges(provider.GetRequiredService<IMeterFactory>(), channel, tracker);
        channel.Writer.TryWrite(new Measurement("d", "c", RegisterArea.Holding, 0, 1, DateTimeOffset.UnixEpoch));
        channel.Writer.TryWrite(new Measurement("d", "c", RegisterArea.Holding, 0, 2, DateTimeOffset.UnixEpoch));
        tracker.For("up").RecordSuccess(DateTimeOffset.UnixEpoch, true, TimeSpan.Zero);
        tracker.For("down").RecordFailure(DateTimeOffset.UnixEpoch, new IOException());

        var observed = new Dictionary<string, long>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Scope is not null && instrument.Meter.Name == GatewayTelemetry.MeterName && instrument.Meter.Scope == provider.GetRequiredService<IMeterFactory>())
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<int>((i, v, _, _) => observed[i.Name] = v);
        listener.Start();
        listener.RecordObservableInstruments();
        await gauges.StartAsync(CancellationToken.None);

        Assert.Equal(2, observed[GatewayTelemetry.ChannelDepthGauge]);
        Assert.Equal(1, observed[GatewayTelemetry.DevicesConnectedGauge]);
    }

    [Fact]
    public async Task Registration_ExposesDeviceAndChannelHealthChecks()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gateway:Devices:0:Name"] = "press-01",
        }).Build();
        await using var provider = new ServiceCollection().AddLogging().AddShopFloorGateway(config).BuildServiceProvider();

        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync();

        Assert.Equal(new[] { "channel", "devices" }, report.Entries.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(HealthStatus.Healthy, report.Status); // start-up grace, empty channel
        Assert.Contains(provider.GetServices<IHealthCheckPublisher>(), p => p is HealthStatusLogger);
    }

    private sealed class FixedReader(bool fail = false, ushort[]? words = null) : IRegisterReader
    {
        public Task<ushort[]> ReadRegistersAsync(RegisterArea area, int startAddress, int count, CancellationToken cancellationToken)
            => fail ? Task.FromException<ushort[]>(new IOException("down")) : Task.FromResult(words?[startAddress..(startAddress + count)] ?? new ushort[count]);

        public void Dispose()
        {
        }
    }
}
