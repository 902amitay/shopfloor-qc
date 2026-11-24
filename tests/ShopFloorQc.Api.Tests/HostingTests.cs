using System.Net;
using ShopFloorQc.Storage;

namespace ShopFloorQc.Api.Tests;

public class HostingTests
{
    /// <summary>A store whose every call fails, to exercise error handling and health.</summary>
    private sealed class BrokenStore : IQcStore
    {
        private static Task<T> Fail<T>() => Task.FromException<T>(new InvalidOperationException("db password=hunter2 at 10.0.0.5"));

        public Task AddMeasurementsAsync(IReadOnlyCollection<MeasurementRecord> measurements, CancellationToken cancellationToken) => Fail<bool>();

        public Task AddViolationsAsync(IReadOnlyCollection<ViolationRecord> violations, CancellationToken cancellationToken) => Fail<bool>();

        public Task UpsertLimitsAsync(LimitsRecord limits, CancellationToken cancellationToken) => Fail<bool>();

        public Task UpsertDeviceStatusAsync(DeviceStatusRecord status, CancellationToken cancellationToken) => Fail<bool>();

        public Task<IReadOnlyList<DeviceStatusRecord>> ListDevicesAsync(CancellationToken cancellationToken) => Fail<IReadOnlyList<DeviceStatusRecord>>();

        public Task<IReadOnlyList<CharacteristicSummary>> ListCharacteristicsAsync(string? device, CancellationToken cancellationToken) => Fail<IReadOnlyList<CharacteristicSummary>>();

        public Task<IReadOnlyList<MeasurementRecord>> GetMeasurementsAsync(string device, string characteristic, QueryWindow window, CancellationToken cancellationToken) => Fail<IReadOnlyList<MeasurementRecord>>();

        public Task<LimitsRecord?> GetLimitsAsync(string device, string characteristic, CancellationToken cancellationToken) => Fail<LimitsRecord?>();

        public Task<IReadOnlyList<ViolationRecord>> ListViolationsAsync(string? device, string? characteristic, QueryWindow window, CancellationToken cancellationToken) => Fail<IReadOnlyList<ViolationRecord>>();

        public Task<bool> PingAsync(CancellationToken cancellationToken) => Fail<bool>();
    }

    [Fact]
    public async Task Health_HealthyStore_Returns200StatusOnly()
    {
        await using var factory = new ApiFactory(new InMemoryQcStore());
        using var client = factory.CreateClient();

        using var ready = await client.GetAsync("/health");
        using var live = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("Healthy", await ready.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task Health_BrokenStore_Returns503_WithoutLeakingDetails_LivenessStaysUp()
    {
        await using var factory = new ApiFactory(new BrokenStore(), "Production");
        using var client = factory.CreateClient();

        using var ready = await client.GetAsync("/health");
        var body = await ready.Content.ReadAsStringAsync();
        using var live = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ready.StatusCode);
        Assert.Equal("Unhealthy", body);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }

    [Fact]
    public async Task UnhandledException_Returns500ProblemDetails_WithoutExceptionText()
    {
        await using var factory = new ApiFactory(new BrokenStore(), "Production");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/devices");
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("hunter2", body, StringComparison.Ordinal);
        Assert.DoesNotContain("InvalidOperationException", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OpenApi_IsNotExposed_InProductionByDefault()
    {
        await using var factory = new ApiFactory(new InMemoryQcStore(), "Production");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task UnparsableQueryValue_InProduction_Returns400ProblemDetails()
    {
        await using var factory = new ApiFactory(new InMemoryQcStore(), "Production");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/violations?from=yesterday");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }
}
