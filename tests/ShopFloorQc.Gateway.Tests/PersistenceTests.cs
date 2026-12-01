using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ShopFloorQc.Storage;

namespace ShopFloorQc.Gateway.Tests;

public class PersistenceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 8, 0, 0, TimeSpan.Zero);

    internal static (PersistenceBuffer Buffer, PersistenceService Service, DeviceStatusTracker Tracker) Create(IQcStore store, StorageOptions? options = null)
    {
        var o = Options.Create(options ?? new StorageOptions());
        var buffer = new PersistenceBuffer(o, NullLogger<PersistenceBuffer>.Instance);
        var tracker = new DeviceStatusTracker(TimeProvider.System);
        var service = new PersistenceService(buffer, store, tracker, TimeProvider.System, o, NullLogger<PersistenceService>.Instance);
        return (buffer, service, tracker);
    }

    /// <summary>30 readings: 25 baseline (+/-0.01 around 25.0), 4 in control, then a 26.0 outlier.</summary>
    internal static IEnumerable<Measurement> Readings() => Enumerable.Range(0, 30)
        .Select(i => new Measurement("press-01", "bore", RegisterArea.Holding, 0, i == 29 ? 26.0 : 25.0 + (((i % 3) - 1) * 0.01), T0.AddSeconds(i)));

    [Fact]
    public async Task SpcMonitor_QueuesMeasurementsLimitsAndViolations_ServiceWritesThem()
    {
        var store = new InMemoryQcStore();
        var (buffer, service, tracker) = Create(store);
        tracker.For("press-01").RecordSuccess(T0.AddSeconds(29), fresh: true, TimeSpan.FromMilliseconds(5));
        var monitor = new SpcMonitorService(new MeasurementChannel(10), Options.Create(new GatewayOptions { SpcBaselineSize = 25 }), NullLogger<SpcMonitorService>.Instance, buffer);

        foreach (var m in Readings())
        {
            monitor.Process(m);
        }

        Assert.Equal(30 + 1 + 1, buffer.Depth); // measurements + limits + one rule-1 violation
        await service.FlushAsync(default);

        Assert.Equal(0, buffer.Depth);
        Assert.Equal(30, (await store.GetMeasurementsAsync("press-01", "bore", new QueryWindow(null, null, 100), default)).Count);
        var limits = await store.GetLimitsAsync("press-01", "bore", default);
        Assert.NotNull(limits);
        Assert.Equal(25, limits.BaselineSize);
        Assert.Equal(T0.AddSeconds(24), limits.EstablishedAt);
        var violation = Assert.Single(await store.ListViolationsAsync(null, null, new QueryWindow(null, null, 10), default));
        Assert.Equal((1, 26.0, T0.AddSeconds(29)), (violation.Rule, violation.Value, violation.Timestamp));
        var status = Assert.Single(await store.ListDevicesAsync(default));
        Assert.Equal(("press-01", "Connected"), (status.Device, status.State));
    }

    [Fact]
    public async Task TransientFailure_IsRetried_WithoutLoss()
    {
        var store = new FlakyStore(failuresBeforeSuccess: 1);
        var (buffer, service, _) = Create(store, new StorageOptions { MaxWriteAttempts = 3 });
        buffer.Enqueue(new MeasurementRecord("press-01", "bore", 1, T0));

        await service.FlushAsync(default);

        Assert.Single(await store.Inner.GetMeasurementsAsync("press-01", "bore", new QueryWindow(null, null, 10), default));
        Assert.Equal((0L, 1L, 0), (buffer.DroppedCount, buffer.FailedWrites, buffer.ConsecutiveFailures));
    }

    [Fact]
    public async Task PersistentFailure_DropsBatchAfterMaxAttempts_HealthDegradedUntilRecovery()
    {
        var store = new FlakyStore(failuresBeforeSuccess: int.MaxValue);
        var (buffer, service, _) = Create(store, new StorageOptions { MaxWriteAttempts = 2 });
        var health = new PersistenceHealthCheck(buffer);
        buffer.Enqueue(new MeasurementRecord("press-01", "bore", 1, T0));
        buffer.Enqueue(new MeasurementRecord("press-01", "bore", 2, T0.AddSeconds(1)));

        await service.FlushAsync(default); // batch: 2 attempts then dropped; no device statuses to write

        Assert.Equal((2L, 2L, 2), (buffer.DroppedCount, buffer.FailedWrites, buffer.ConsecutiveFailures));
        var degraded = await health.CheckHealthAsync(new HealthCheckContext());
        Assert.Equal(HealthStatus.Degraded, degraded.Status);
        Assert.DoesNotContain("password", degraded.Description, StringComparison.OrdinalIgnoreCase);

        store.Recover();
        buffer.Enqueue(new MeasurementRecord("press-01", "bore", 3, T0.AddSeconds(2)));
        await service.FlushAsync(default);

        Assert.Equal(0, buffer.ConsecutiveFailures);
        Assert.Equal(HealthStatus.Healthy, (await health.CheckHealthAsync(new HealthCheckContext())).Status);
        Assert.Equal([3.0], (await store.Inner.GetMeasurementsAsync("press-01", "bore", new QueryWindow(null, null, 10), default)).Select(m => m.Value));
    }

    [Fact]
    public async Task FullBuffer_DropsOldest_AndCounts()
    {
        var store = new InMemoryQcStore();
        var (buffer, service, _) = Create(store, new StorageOptions { QueueCapacity = 100, BatchSize = 30 });

        for (var i = 0; i < 150; i++)
        {
            buffer.Enqueue(new MeasurementRecord("press-01", "bore", i, T0.AddSeconds(i)));
        }

        Assert.Equal((100, 50L), (buffer.Depth, buffer.DroppedCount));
        await service.FlushAsync(default);
        var stored = await store.GetMeasurementsAsync("press-01", "bore", new QueryWindow(null, null, 1000), default);
        Assert.Equal(Enumerable.Range(50, 100).Select(i => (double)i), stored.Select(m => m.Value));
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("None", false)]
    [InlineData("InMemory", true)]
    public void Registration_PersistenceOnlyWhenAStoreIsConfigured(string? provider, bool expected)
    {
        var values = new Dictionary<string, string?>();
        if (provider is not null)
        {
            values["Storage:Provider"] = provider;
        }

        var services = new ServiceCollection().AddShopFloorGateway(new ConfigurationBuilder().AddInMemoryCollection(values).Build());

        Assert.Equal(expected, services.Any(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(PersistenceService)));
        Assert.Equal(expected, services.Any(d => d.ServiceType == typeof(PersistenceBuffer)));
    }

    /// <summary>Fails the first N write calls, then delegates to an in-memory store.</summary>
    private sealed class FlakyStore(int failuresBeforeSuccess) : IQcStore
    {
        private int _remaining = failuresBeforeSuccess;

        public InMemoryQcStore Inner { get; } = new();

        public void Recover() => _remaining = 0;

        private Task Gate() => _remaining-- > 0 ? Task.FromException(new InvalidOperationException("db down (Password=should-not-leak)")) : Task.CompletedTask;

        public async Task AddMeasurementsAsync(IReadOnlyCollection<MeasurementRecord> measurements, CancellationToken cancellationToken)
        {
            await Gate();
            await Inner.AddMeasurementsAsync(measurements, cancellationToken);
        }

        public async Task AddViolationsAsync(IReadOnlyCollection<ViolationRecord> violations, CancellationToken cancellationToken) => await Inner.AddViolationsAsync(violations, cancellationToken);

        public async Task UpsertLimitsAsync(LimitsRecord limits, CancellationToken cancellationToken) => await Inner.UpsertLimitsAsync(limits, cancellationToken);

        public async Task UpsertDeviceStatusAsync(DeviceStatusRecord status, CancellationToken cancellationToken) => await Inner.UpsertDeviceStatusAsync(status, cancellationToken);

        public Task<IReadOnlyList<DeviceStatusRecord>> ListDevicesAsync(CancellationToken cancellationToken) => Inner.ListDevicesAsync(cancellationToken);

        public Task<IReadOnlyList<CharacteristicSummary>> ListCharacteristicsAsync(string? device, CancellationToken cancellationToken) => Inner.ListCharacteristicsAsync(device, cancellationToken);

        public Task<IReadOnlyList<MeasurementRecord>> GetMeasurementsAsync(string device, string characteristic, QueryWindow window, CancellationToken cancellationToken) => Inner.GetMeasurementsAsync(device, characteristic, window, cancellationToken);

        public Task<LimitsRecord?> GetLimitsAsync(string device, string characteristic, CancellationToken cancellationToken) => Inner.GetLimitsAsync(device, characteristic, cancellationToken);

        public Task<IReadOnlyList<ViolationRecord>> ListViolationsAsync(string? device, string? characteristic, QueryWindow window, CancellationToken cancellationToken) => Inner.ListViolationsAsync(device, characteristic, window, cancellationToken);

        public Task<IReadOnlyList<AlertRecord>> ListAlertsAsync(string? state, string? device, QueryWindow window, CancellationToken cancellationToken) => Inner.ListAlertsAsync(state, device, window, cancellationToken);

        public Task<AcknowledgeAlertResult> AcknowledgeAlertAsync(long id, string acknowledgedBy, string? note, DateTimeOffset acknowledgedAt, CancellationToken cancellationToken) => Inner.AcknowledgeAlertAsync(id, acknowledgedBy, note, acknowledgedAt, cancellationToken);

        public Task<bool> PingAsync(CancellationToken cancellationToken) => Task.FromResult(true);
    }
}
