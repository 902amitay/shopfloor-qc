using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Time.Testing;
using ShopFloorQc.Storage;
using static ShopFloorQc.Api.ApiAuthentication;

namespace ShopFloorQc.Api.Tests;

/// <summary>Rate limiting and request timeouts (#41), in Production with real bearer tokens.</summary>
public class ProtectionTests
{
    private const string DevicesUrl = "/api/v1/devices";

    private static ApiFactory Factory(IQcStore? store = null, int permits = 3, int timeoutSeconds = 10, TimeProvider? clock = null, IPAddress? remoteAddress = null) =>
        new(store ?? new InMemoryQcStore(), "Production", new Dictionary<string, string>
        {
            ["Api:RateLimitPermits"] = permits.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["Api:RateLimitWindowSeconds"] = "60",
            ["Api:RequestTimeoutSeconds"] = timeoutSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
        }, clientRole: null, rateLimitClock: clock, remoteAddress: remoteAddress);

    private static string RetryAfter(HttpResponseMessage response) => response.Headers.GetValues("Retry-After").Single();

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
        await using var factory = Factory(permits: 3, clock: new FakeTimeProvider(DateTimeOffset.UnixEpoch));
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
        // All three permits were taken in the first segment, so the first one returns when that segment leaves the
        // 60 s window: Retry-After is the full window, not one segment.
        Assert.Equal("60", RetryAfter(limited));

        // A new token for the same subject shares the budget; another subject has its own.
        using var aliceAgain = await Get(client, DevicesUrl, TestJwt.Create([Roles.Viewer], subject: "alice"));
        Assert.Equal((HttpStatusCode)429, aliceAgain.StatusCode);
        using var bobOk = await Get(client, DevicesUrl, bob);
        Assert.Equal(HttpStatusCode.OK, bobOk.StatusCode);
    }

    [Fact]
    public async Task RateLimit_RetryAfter_IsExact_AndARequestSucceedsAfterWaitingIt()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        await using var factory = Factory(permits: 3, clock: clock);
        using var client = factory.CreateClient();
        var token = TestJwt.Create([Roles.Viewer], subject: "carol");

        using (var first = await Get(client, DevicesUrl, token))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode); // t = 0 s, segment [0, 10)
        }

        clock.Advance(TimeSpan.FromSeconds(25.5)); // segment [20, 30)
        for (var i = 0; i < 2; i++)
        {
            using var ok = await Get(client, DevicesUrl, token);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var limited = await Get(client, DevicesUrl, token);
        Assert.Equal((HttpStatusCode)429, limited.StatusCode);
        // The oldest permit (t = 0) leaves the window at t = 60 s: 34.5 s from now, rounded up.
        var retryAfter = int.Parse(RetryAfter(limited), System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(35, retryAfter);

        clock.Advance(TimeSpan.FromSeconds(retryAfter - 1));
        using var tooEarly = await Get(client, DevicesUrl, token);
        Assert.Equal((HttpStatusCode)429, tooEarly.StatusCode);
        Assert.Equal("1", RetryAfter(tooEarly));

        clock.Advance(TimeSpan.FromSeconds(1)); // Retry-After seconds after the first rejection
        using var afterWaiting = await Get(client, DevicesUrl, token);
        Assert.Equal(HttpStatusCode.OK, afterWaiting.StatusCode);

        // The window is full again; the next permit is the ones taken at t = 25.5 s (segment ends at 80 s; now 60.5 s).
        using var again = await Get(client, DevicesUrl, token);
        Assert.Equal((HttpStatusCode)429, again.StatusCode);
        Assert.Equal("20", RetryAfter(again));
    }

    [Theory]
    [InlineData(null, 60)] // no metadata: the full window
    [InlineData(12.2, 13)] // rounded up
    [InlineData(0.2, 1)] // at least one second
    [InlineData(60.0, 60)]
    public void RetryAfterSeconds_UsesLeaseMetadata_ElseTheFullWindow(double? leaseSeconds, int expected)
    {
        using var lease = new RejectedLease(leaseSeconds is null ? null : TimeSpan.FromSeconds(leaseSeconds.Value));

        Assert.Equal(expected, ApiProtection.RetryAfterSeconds(lease, TimeSpan.FromSeconds(60)));
    }

    public static TheoryData<string> SpoofableHeaders => new() { "X-Forwarded-For", "X-Real-IP", "Forwarded" };

    private static string SpoofedValue(string header, int i) =>
        header == "Forwarded" ? $"for=198.51.100.{i};proto=https" : $"198.51.100.{i}";

    [Theory]
    [MemberData(nameof(SpoofableHeaders))]
    public async Task RateLimit_RotatingForwardedHeaders_DoesNotEscapeTheLimit(string header)
    {
        await using var factory = Factory(permits: 2, clock: new FakeTimeProvider(DateTimeOffset.UnixEpoch), remoteAddress: IPAddress.Parse("203.0.113.10"));
        using var client = factory.CreateClient();
        var statuses = new List<HttpStatusCode>();
        var userStatuses = new List<HttpStatusCode>();
        var token = TestJwt.Create([Roles.Viewer], subject: "dave");

        for (var i = 1; i <= 4; i++)
        {
            using var anonymous = new HttpRequestMessage(HttpMethod.Get, DevicesUrl);
            anonymous.Headers.TryAddWithoutValidation(header, SpoofedValue(header, i));
            using var response = await client.SendAsync(anonymous);
            statuses.Add(response.StatusCode);

            using var authenticated = new HttpRequestMessage(HttpMethod.Get, DevicesUrl);
            authenticated.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            authenticated.Headers.TryAddWithoutValidation(header, SpoofedValue(header, i + 100));
            using var userResponse = await client.SendAsync(authenticated);
            userStatuses.Add(userResponse.StatusCode);
        }

        // Partitioned on the connection address (anonymous) and on the user (authenticated), whatever the headers say.
        Assert.Equal([HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, (HttpStatusCode)429, (HttpStatusCode)429], statuses);
        Assert.Equal([HttpStatusCode.OK, HttpStatusCode.OK, (HttpStatusCode)429, (HttpStatusCode)429], userStatuses);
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
    public void PartitionKey_IgnoresForwardedHeaders()
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.10");
        context.Request.Headers["X-Forwarded-For"] = "198.51.100.1, 198.51.100.2";
        context.Request.Headers["X-Real-IP"] = "198.51.100.3";
        context.Request.Headers["Forwarded"] = "for=198.51.100.4";

        Assert.Equal("ip:203.0.113.10", ApiProtection.PartitionKey(context));
    }

    [Fact]
    public void Limiter_TracksIdleAndStatistics_OnItsClock()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        using var limiter = new ClientSlidingWindowLimiter(2, TimeSpan.FromSeconds(60), 6, clock);

        Assert.Equal(TimeSpan.Zero, limiter.IdleDuration);
        using (var lease = limiter.AttemptAcquire())
        {
            Assert.True(lease.IsAcquired);
        }

        Assert.Null(limiter.IdleDuration); // a permit is in the window
        Assert.Equal(1, limiter.GetStatistics()!.CurrentAvailablePermits);
        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.Null(limiter.IdleDuration);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(4), limiter.IdleDuration); // idle since t = 60 s
        Assert.Equal(2, limiter.GetStatistics()!.CurrentAvailablePermits);
        Assert.Throws<ArgumentOutOfRangeException>(() => limiter.AttemptAcquire(3));
    }

    [Fact]
    public void PartitionKey_UsesIssuerAndSubject_ForAuthenticatedUsers_ElseRemoteAddress()
    {
        var user = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("sub", "alice"),
                new Claim("iss", "iss-a"),
            ], "Bearer")),
        };
        var anonymous = new DefaultHttpContext();
        anonymous.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.7");
        var unauthenticatedWithClaims = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "mallory"), new Claim("iss", "iss-m")])) };
        unauthenticatedWithClaims.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.8");
        var nameidOnly = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, "alice", ClaimValueTypes.String, "iss-a"),
                new Claim("nameid", "alice", ClaimValueTypes.String, "iss-a"),
                new Claim("iss", "iss-a"),
            ], "Bearer")),
        };
        nameidOnly.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.9");

        Assert.Equal("user:iss-a|alice", ApiProtection.PartitionKey(user));
        Assert.Equal("ip:192.0.2.7", ApiProtection.PartitionKey(anonymous));
        Assert.Equal("ip:192.0.2.8", ApiProtection.PartitionKey(unauthenticatedWithClaims)); // claims without authentication do not count
        Assert.Equal("ip:192.0.2.9", ApiProtection.PartitionKey(nameidOnly)); // nameid / NameIdentifier is not an identity
    }

    private sealed class RejectedLease(TimeSpan? retryAfter) : System.Threading.RateLimiting.RateLimitLease
    {
        public override bool IsAcquired => false;

        public override IEnumerable<string> MetadataNames => retryAfter is null ? [] : [System.Threading.RateLimiting.MetadataName.RetryAfter.Name];

        public override bool TryGetMetadata(string metadataName, out object? metadata)
        {
            metadata = retryAfter;
            return retryAfter is not null && metadataName == System.Threading.RateLimiting.MetadataName.RetryAfter.Name;
        }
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

        public Task<IReadOnlyList<AlertRecord>> ListAlertsAsync(string? state, string? device, QueryWindow window, CancellationToken cancellationToken) => inner.ListAlertsAsync(state, device, window, cancellationToken);

        public Task<AcknowledgeAlertResult> AcknowledgeAlertAsync(long id, string acknowledgedBy, string? note, DateTimeOffset acknowledgedAt, CancellationToken cancellationToken) => inner.AcknowledgeAlertAsync(id, acknowledgedBy, note, acknowledgedAt, cancellationToken);
    }
}
