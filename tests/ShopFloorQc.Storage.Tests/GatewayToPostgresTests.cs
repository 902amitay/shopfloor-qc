using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ShopFloorQc.Gateway;

namespace ShopFloorQc.Storage.Tests;

/// <summary>Gateway SPC monitor -> persistence buffer -> PostgreSQL -> Web API, in one process.</summary>
public class GatewayToPostgresTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 8, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task GatewayWrites_ApiReadsChartAndViolation()
    {
        await using var db = await PostgresTestDatabase.CreateAsync();
        var options = Options.Create(new StorageOptions());
        var buffer = new PersistenceBuffer(options, NullLogger<PersistenceBuffer>.Instance);
        var tracker = new DeviceStatusTracker(TimeProvider.System);
        tracker.For("press-01").RecordSuccess(T0.AddSeconds(29), fresh: true, TimeSpan.FromMilliseconds(5));
        var service = new PersistenceService(buffer, db.CreateStore(), tracker, TimeProvider.System, options, NullLogger<PersistenceService>.Instance);
        var monitor = new SpcMonitorService(new MeasurementChannel(10), Options.Create(new GatewayOptions { SpcBaselineSize = 25 }), NullLogger<SpcMonitorService>.Instance, buffer);

        for (var i = 0; i < 30; i++)
        {
            monitor.Process(new Measurement("press-01", "bore", RegisterArea.Holding, 0, i == 29 ? 26.0 : 25.0 + (((i % 3) - 1) * 0.01), T0.AddSeconds(i)));
        }

        await service.FlushAsync(default);
        Assert.Equal((0, 0L), (buffer.Depth, buffer.DroppedCount));

        await using var api = new PostgresApiFactory(db.ConnectionString);
        using var client = api.CreateClient();
        using var chart = JsonDocument.Parse(await client.GetStringAsync("/api/v1/devices/press-01/characteristics/bore/chart"));
        using var violations = JsonDocument.Parse(await client.GetStringAsync("/api/v1/violations"));
        using var devices = JsonDocument.Parse(await client.GetStringAsync("/api/v1/devices"));

        Assert.Equal("frozen", chart.RootElement.GetProperty("limits").GetProperty("source").GetString());
        Assert.Equal(25, chart.RootElement.GetProperty("limits").GetProperty("baselineSize").GetInt32());
        Assert.Equal(30, chart.RootElement.GetProperty("points").GetArrayLength());
        Assert.Equal("out-of-control", chart.RootElement.GetProperty("status").GetString());
        var v = Assert.Single(violations.RootElement.EnumerateArray());
        Assert.Equal((1, 26.0), (v.GetProperty("rule").GetInt32(), v.GetProperty("value").GetDouble()));
        Assert.Equal("Connected", Assert.Single(devices.RootElement.EnumerateArray()).GetProperty("state").GetString());
    }
}
