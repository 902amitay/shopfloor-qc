using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace ShopFloorQc.Gateway.Tests;

public sealed class HealthFilePublisherTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sfqc-health-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private static HealthReport Report(HealthStatus status) => new(
        new Dictionary<string, HealthReportEntry> { ["devices"] = new(status, "press-01 (failing) secret-detail", TimeSpan.Zero, null, null) },
        TimeSpan.Zero);

    [Fact]
    public async Task WritesStatusAndTime_OnEveryPublish_WithoutDetails()
    {
        var path = Path.Combine(_dir, "nested", "gateway.health");
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 24, 17, 0, 0, TimeSpan.Zero));
        var publisher = new HealthFilePublisher(Options.Create(new GatewayOptions { HealthFilePath = path }), time);

        await publisher.PublishAsync(Report(HealthStatus.Degraded), default);
        Assert.Equal("Degraded 2026-11-24T17:00:00.0000000+00:00\n", await File.ReadAllTextAsync(path));

        time.Advance(TimeSpan.FromSeconds(15));
        await publisher.PublishAsync(Report(HealthStatus.Healthy), default);
        var text = await File.ReadAllTextAsync(path);

        Assert.StartsWith("Healthy 2026-11-24T17:00:15", text, StringComparison.Ordinal);
        Assert.DoesNotContain("secret-detail", text, StringComparison.Ordinal);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task NoPath_WritesNothing()
    {
        var publisher = new HealthFilePublisher(Options.Create(new GatewayOptions()), TimeProvider.System);

        await publisher.PublishAsync(Report(HealthStatus.Healthy), default);

        Assert.False(Directory.Exists(_dir));
    }
}
