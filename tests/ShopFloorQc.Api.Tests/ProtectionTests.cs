using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using ShopFloorQc.Storage;
using static ShopFloorQc.Api.ApiAuthentication;

namespace ShopFloorQc.Api.Tests;

/// <summary>Rate limiting and request timeouts (#41), in Production with real bearer tokens.</summary>
public class ProtectionTests
{
    private const string DevicesUrl = "/api/v1/devices";

    private static ApiFactory Factory(IQcStore? store = null, int permits = 3, int timeoutSeconds = 10) =>
        new(store ?? new InMemoryQcStore(), "Production", new Dictionary<string, string>
        {
            ["Api:RateLimitPermits"] = permits.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Api:RateLimitWindowSeconds"] = "60",
            ["Api:RequestTimeoutSeconds"] = timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, clientRole: null);

    private static async Task<HttpResponseMessage> Get(HttpClient client, string url, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> AssertProblem(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal((int)status, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        return doc.RootElement.Clone();
    }

    [Fact]
    public async Task RateLimit_PerUser_Returns429ProblemWithRetryAfter_AndOtherUsersAreUnaffected()
    {
        await using var factory = Factory(permits: 3);
        using var client = factory.CreateClient();
        var alice = TestJwt.Create([Roles.Viewer], subject: "alice");
        var bob = TestJwt.Create([Roles.Viewer], subject: "bob");

        for (var i = 0; i < 3; i++)
        {
            using var ok = await Get(client, DevicesUrl, alice);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var limited = await Get(client, DevicesUrl, alice);
        var problem = await AssertProblem(limited, (HttpStatusCode)429);
        Assert.Contains("Retry-After", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.Equal("https://www.rfc-editor.org/rfc/rfc6585#section-4", problem.GetProperty("type").GetString());
        // Sliding window of 60 s in 6 segments: a permit is back after at most one segment (10 s).
        Assert.Equal("10", limited.Headers.GetValues("Retry-After").Single());

        // A new token for the same subject shares the budget; another subject has its own.
        using var aliceAgain = await Get(client, DevicesUrl, TestJwt.Create([Roles.Viewer], subject: "alice"));
        Assert.Equal((HttpStatusCode)429, aliceAgain.StatusCode);
        using var bobOk = await Get(client, DevicesUrl, bob);
        Assert.Equal(HttpStatusCode.OK, bobOk.StatusCode);
    }

    [Fact]
    public async Task RateLimit_UnauthenticatedRequests_AreLimitedByClientAddress_BeforeAuthorization()
    {
        await using var factory = Factory(permits: 2);
        using var client = factory.CreateClient();

        using var first = await Get(client, DevicesUrl, null);
        using var second = await Get(client, DevicesUrl, "not-a-jwt");
        using var third = await Get(client, DevicesUrl, null);

        Assert.Equal(HttpStatusCode.Unauthorized, first.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, second.StatusCode);
        await AssertProblem(third, (HttpStatusCode)429); // token guessing is throttled too
        using var user = await Get(client, DevicesUrl, TestJwt.Create([Roles.Viewer]));
        Assert.Equal(HttpStatusCode.OK, user.StatusCode); // authenticated users have their own partition
    }

    [Fact]
    public async Task RateLimit_ForbiddenRequests_CountAgainstTheUser()
    {
        await using var factory = Factory(permits: 1);
        using var client = factory.CreateClient();
        var guest = TestJwt.Create(["Guest"], subject: "guest");

        using var forbidden = await Get(client, DevicesUrl, guest);
        using var limited = await Get(client, DevicesUrl, guest);

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        await AssertProblem(limited, (HttpStatusCode)429);
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/health/live")]
    public async Task HealthEndpoints_AreNotRateLimited(string url)
    {
        await using var factory = Factory(permits: 1);
        using var client = factory.CreateClient();

        for (var i = 0; i < 10; i++)
        {
            using var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
    }

    [Fact]
    public async Task RequestTimeout_CancelsTheStoreCall_AndReturns504Problem()
    {
        var store = new BlockingStore();
        await using var factory = Factory(store, permits: 100, timeoutSeconds: 1);
        using var client = factory.CreateClient();

        var watch = Stopwatch.StartNew();
        using var response = await Get(client, DevicesUrl, TestJwt.Create([Roles.Viewer]));
        watch.Stop();

        var problem = await AssertProblem(response, HttpStatusCode.GatewayTimeout);
        Assert.Contains("cancelled", problem.GetProperty("detail").GetString(), StringComparison.Ordinal);
        Assert.True(await store.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10)), "the store's cancellation token was not cancelled");
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(0.9), TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task RequestTimeout_DoesNotApplyToHealth()
    {
        var store = new BlockingStore(pingDelay: TimeSpan.FromSeconds(1.5));
        await using var factory = Factory(store, timeoutSeconds: 1);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode); // 1.5 s ping, 1 s API timeout: health is exempt
    }

    [Theory]
    [InlineData("Api:RateLimitPermits", "0")]
    [InlineData("Api:RateLimitWindowSeconds", "0")]
    [InlineData("Api:RequestTimeoutSeconds", "0")]
    [InlineData("Api:RequestTimeoutSeconds", "301")]
    public async Task InvalidProtectionSettings_FailAtStartup(string key, string value)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production", ApplicationName = typeof(Program).Assembly.GetName().Name });
        builder.Configuration.AddInMemoryCollection(TestJwt.Settings.Select(kv => new KeyValuePair<string, string?>(kv.Key, kv.Value)));
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Urls"] = "http://127.0.0.1:0", ["AllowedHosts"] = "localhost", [key] = value });
        builder.AddShopFloorApi();
        await using var app = builder.Build();
        app.UseShopFloorApi();

        var ex = await Assert.ThrowsAsync<Microsoft.Extensions.Options.OptionsValidationException>(() => app.StartAsync());

        Assert.Contains(key.Split(':')[1], ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PartitionKey_UsesIssuerAndSubject_ForAuthenticatedUsers_ElseRemoteAddress()
    {
        var user = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "alice", ClaimValueTypes.String, "iss-a")], "Bearer")),
        };
        var anonymous = new DefaultHttpContext();
        anonymous.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.7");
        var unauthenticatedWithClaims = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "mallory")])) };
        unauthenticatedWithClaims.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.8");

        Assert.Equal("user:iss-a|alice", ApiProtection.PartitionKey(user));
        Assert.Equal("ip:192.0.2.7", ApiProtection.PartitionKey(anonymous));
        Assert.Equal("ip:192.0.2.8", ApiProtection.PartitionKey(unauthenticatedWithClaims)); // claims without authentication do not count
    }

    /// <summary>A store whose device list blocks until the request's cancellation token fires.</summary>
    private sealed class BlockingStore(TimeSpan? pingDelay = null) : IQcStore
    {
        private readonly InMemoryQcStore inner = new();

        public TaskCompletionSource<bool> Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<IReadOnlyList<DeviceStatusRecord>> ListDevicesAsync(CancellationToken cancellationToken)
        {
            try
            {
                // Bounded, so a handler that ignores the token fails the test instead of hanging it.
                await Task.Delay(TimeSpan.FromSeconds(15), cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Cancelled.TrySetResult(true);
                throw;
            }

            return [];
        }

        public async Task<bool> PingAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(pingDelay ?? TimeSpan.Zero, cancellationToken);
            return true;
        }

        public Task AddMeasurementsAsync(IReadOnlyCollection<MeasurementRecord> measurements, CancellationToken cancellationToken) => inner.AddMeasurementsAsync(measurements, cancellationToken);

        public Task AddViolationsAsync(IReadOnlyCollection<ViolationRecord> violations, CancellationToken cancellationToken) => inner.AddViolationsAsync(violations, cancellationToken);

        public Task UpsertLimitsAsync(LimitsRecord limits, CancellationToken cancellationToken) => inner.UpsertLimitsAsync(limits, cancellationToken);

        public Task UpsertDeviceStatusAsync(DeviceStatusRecord status, CancellationToken cancellationToken) => inner.UpsertDeviceStatusAsync(status, cancellationToken);

        public Task<IReadOnlyList<CharacteristicSummary>> ListCharacteristicsAsync(string? device, CancellationToken cancellationToken) => inner.ListCharacteristicsAsync(device, cancellationToken);

        public Task<IReadOnlyList<MeasurementRecord>> GetMeasurementsAsync(string device, string characteristic, QueryWindow window, CancellationToken cancellationToken) => inner.GetMeasurementsAsync(device, characteristic, window, cancellationToken);

        public Task<LimitsRecord?> GetLimitsAsync(string device, string characteristic, CancellationToken cancellationToken) => inner.GetLimitsAsync(device, characteristic, cancellationToken);

        public Task<IReadOnlyList<ViolationRecord>> ListViolationsAsync(string? device, string? characteristic, QueryWindow window, CancellationToken cancellationToken) => inner.ListViolationsAsync(device, characteristic, window, cancellationToken);
    }
}
