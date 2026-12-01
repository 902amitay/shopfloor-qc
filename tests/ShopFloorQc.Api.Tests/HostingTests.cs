using System.Net;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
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

        public Task<IReadOnlyList<AlertRecord>> ListAlertsAsync(string? state, string? device, QueryWindow window, CancellationToken cancellationToken) => Fail<IReadOnlyList<AlertRecord>>();

        public Task<AcknowledgeAlertResult> AcknowledgeAlertAsync(long id, string acknowledgedBy, string? note, DateTimeOffset acknowledgedAt, CancellationToken cancellationToken) => Fail<AcknowledgeAlertResult>();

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

    private static void AssertSecurityHeaders(HttpResponseMessage response)
    {
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UnhandledException_500_StillCarriesSecurityHeaders()
    {
        await using var factory = new ApiFactory(new BrokenStore(), "Production");
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/devices");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        AssertSecurityHeaders(response);
    }

    [Fact]
    public async Task ProductionConfig_ListenUrlsAndAllowedHosts_AreLoopbackOnly()
    {
        // Uses the real appsettings.json (content root = the Api project) in Production. Fails if Urls or
        // AllowedHosts is widened (e.g. http://0.0.0.0:5080 or "*").
        await using var factory = new ApiFactory(new InMemoryQcStore(), "Production");
        using var client = factory.CreateClient();
        var configuration = factory.Services.GetRequiredService<IConfiguration>();

        var urls = configuration["urls"];
        var allowedHosts = configuration["AllowedHosts"];

        Assert.False(string.IsNullOrWhiteSpace(urls));
        Assert.False(string.IsNullOrWhiteSpace(allowedHosts));
        Assert.All(urls!.Split(';'), u => Assert.True(NetworkExposure.IsLoopbackUrl(u.Trim()), $"listen URL {u} is not loopback"));
        Assert.DoesNotContain("*", allowedHosts!, StringComparison.Ordinal);
        Assert.Empty(NetworkExposure.FindProblems(urls, allowedHosts));
        Assert.False(configuration.GetValue<bool>("Api:AllowRemoteAccess"));
    }

    [Fact]
    public async Task ProductionConfig_KestrelServerHeader_IsDisabled()
    {
        await using var factory = new ApiFactory(new InMemoryQcStore(), "Production");
        using var client = factory.CreateClient();

        Assert.False(factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value.AddServerHeader);
    }

    [Theory]
    [InlineData("evil.example")]
    [InlineData("10.0.0.5:5080")]
    [InlineData("[::2]")]
    public async Task ForeignHostHeader_InProduction_Returns400ProblemDetails(string host)
    {
        await using var factory = new ApiFactory(new InMemoryQcStore(), "Production");
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Host = host;

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        AssertSecurityHeaders(response);
    }

    [Theory]
    [InlineData("localhost")]
    [InlineData("127.0.0.1:5080")]
    [InlineData("[::1]:5080")]
    public async Task LoopbackHostHeader_InProduction_IsAccepted(string host)
    {
        await using var factory = new ApiFactory(new InMemoryQcStore(), "Production");
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Host = host;

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("urls", "http://0.0.0.0:5080")]
    [InlineData("urls", "http://+:8080")]
    [InlineData("AllowedHosts", "*")]
    [InlineData("AllowedHosts", "")]
    [InlineData("http_ports", "8080")]
    public async Task StartupGuard_RefusesRemoteExposure_WithoutOptIn(string key, string value)
    {
        await using var factory = new ApiFactory(new InMemoryQcStore(), "Production", new Dictionary<string, string> { [key] = value });

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("Refusing to start", (ex.InnerException ?? ex).Message + ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StartupGuard_AllowsRemoteExposure_WithExplicitOptIn()
    {
        await using var factory = new ApiFactory(new InMemoryQcStore(), "Production", new Dictionary<string, string>
        {
            ["urls"] = "http://0.0.0.0:8080",
            ["AllowedHosts"] = "*",
            ["Api:AllowRemoteAccess"] = "true",
        });
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("http://127.0.0.1:5080", "localhost;127.0.0.1", 0)]
    [InlineData("http://localhost:5080;http://[::1]:5080", "localhost;[::1]", 0)]
    [InlineData("http://0.0.0.0:5080", "localhost", 1)]
    [InlineData("http://*:5080", "localhost", 1)]
    [InlineData("http://192.168.1.20:5080", "*", 2)]
    [InlineData("http://127.0.0.1:5080", "example.com", 1)]
    [InlineData(null, "localhost", 0)]
    [InlineData("http://127.0.0.1:5080", null, 1)]
    public void NetworkExposure_FindProblems(string? urls, string? allowedHosts, int expected)
        => Assert.Equal(expected, NetworkExposure.FindProblems(urls, allowedHosts).Count);
}
