using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using ShopFloorQc.Api;

namespace ShopFloorQc.Storage.Tests;

/// <summary>The real API host configured with Storage:Provider=Postgres.</summary>
public sealed class PostgresApiFactory(string connectionString, bool migrateOnStartup = false, IReadOnlyDictionary<string, string>? settings = null) : WebApplicationFactory<ApiOptions>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Production");
        foreach (var (key, value) in ShopFloorQc.Api.Tests.TestJwt.Settings)
        {
            builder.UseSetting(key, value);
        }

        builder.UseSetting("Storage:Provider", "Postgres");
        builder.UseSetting("Storage:MigrateOnStartup", migrateOnStartup ? "true" : "false");
        builder.UseSetting("ConnectionStrings:ShopFloorQc", connectionString);
        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }
    }

    protected override void ConfigureClient(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        base.ConfigureClient(client);
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", ShopFloorQc.Api.Tests.TestJwt.Create(["Viewer"]));
    }
}

public class ApiPostgresTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Health_UnreachableDatabase_Returns503_WithoutConnectionDetails()
    {
        await using var factory = new PostgresApiFactory("Host=127.0.0.1;Port=1;Database=x;Username=sfqc;Password=placeholder-not-secret;Timeout=3");
        using var client = factory.CreateClient();

        using var health = await client.GetAsync("/health");
        using var devices = await client.GetAsync("/api/v1/devices");
        var healthBody = await health.Content.ReadAsStringAsync();
        var devicesBody = await devices.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, health.StatusCode);
        Assert.Equal("Unhealthy", healthBody);
        Assert.Equal(HttpStatusCode.InternalServerError, devices.StatusCode);
        foreach (var body in new[] { healthBody, devicesBody })
        {
            Assert.DoesNotContain("placeholder-not-secret", body, StringComparison.Ordinal);
            Assert.DoesNotContain("127.0.0.1", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Npgsql", body, StringComparison.Ordinal);
        }
    }

    [PostgresFact]
    public async Task Api_ReadsDataWrittenToPostgres()
    {
        await using var db = await PostgresTestDatabase.CreateAsync();
        var store = db.CreateStore();
        await store.AddMeasurementsAsync(Enumerable.Range(0, 30).Select(i => new MeasurementRecord("press-01", "bore", i == 29 ? 26.0 : 25.0 + ((i % 3) - 1) * 0.01, T0.AddSeconds(i))).ToList(), default);
        await store.UpsertLimitsAsync(new LimitsRecord("press-01", "bore", 25.0, 0.01, 25.03, 24.97, 0.0369, 25, T0.AddSeconds(24)), default);
        await store.AddViolationsAsync([new ViolationRecord("press-01", "bore", 1, 26.0, T0.AddSeconds(29))], default);
        await store.UpsertDeviceStatusAsync(new DeviceStatusRecord("press-01", "Connected", T0.AddSeconds(29), T0.AddSeconds(29), 0, T0.AddSeconds(30)), default);

        await using var factory = new PostgresApiFactory(db.ConnectionString);
        using var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        using var devices = JsonDocument.Parse(await client.GetStringAsync("/api/v1/devices"));
        var press = Assert.Single(devices.RootElement.EnumerateArray());
        Assert.Equal("Connected", press.GetProperty("state").GetString());

        using var chart = JsonDocument.Parse(await client.GetStringAsync("/api/v1/devices/press-01/characteristics/bore/chart?limit=10"));
        Assert.Equal("frozen", chart.RootElement.GetProperty("limits").GetProperty("source").GetString());
        Assert.Equal("out-of-control", chart.RootElement.GetProperty("status").GetString());
        Assert.Equal(10, chart.RootElement.GetProperty("points").GetArrayLength());

        using var violations = JsonDocument.Parse(await client.GetStringAsync("/api/v1/violations?device=press-01"));
        Assert.Equal(1, Assert.Single(violations.RootElement.EnumerateArray()).GetProperty("rule").GetInt32());
    }

    [PostgresFact]
    public async Task MigrateOnStartup_CreatesSchema_OnEmptyDatabase()
    {
        await using var db = await PostgresTestDatabase.CreateAsync(migrate: false);
        await using var factory = new PostgresApiFactory(db.ConnectionString, migrateOnStartup: true);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/devices");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync());
    }
}

public class ApiPostgresTimeoutTests
{
    [PostgresFact]
    public async Task RequestTimeout_CancelsTheRunningPostgresQuery_AndReturns504()
    {
        await using var db = await PostgresTestDatabase.CreateAsync();
        await using var factory = new PostgresApiFactory(db.ConnectionString, settings: new Dictionary<string, string> { ["Api:RequestTimeoutSeconds"] = "2" });
        using var client = factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/v1/devices")).StatusCode); // warm up (schema, data source)

        // Hold an exclusive lock so the API's SELECT on measurements blocks inside PostgreSQL.
        await using var locker = new Npgsql.NpgsqlConnection(db.ConnectionString);
        await locker.OpenAsync();
        await using var tx = await locker.BeginTransactionAsync();
        await using (var lockCmd = new Npgsql.NpgsqlCommand("LOCK TABLE measurements IN ACCESS EXCLUSIVE MODE", locker, tx))
        {
            await lockCmd.ExecuteNonQueryAsync();
        }

        // pg_stat_activity is read from a separate connection: inside the locker's transaction it would be a frozen snapshot.
        await using var monitor = new Npgsql.NpgsqlConnection(db.ConnectionString);
        await monitor.OpenAsync();

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var request = client.GetAsync("/api/v1/devices/press-01/characteristics/bore/measurements");
        Assert.True(await WaitForAsync(() => CountBlockedAsync(monitor), n => n > 0, TimeSpan.FromSeconds(10)), "the API query never blocked in PostgreSQL");

        using var response = await request.WaitAsync(TimeSpan.FromSeconds(20)); // bounded: an ignored token would block until the lock is released
        Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.InRange(watch.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(15));

        // The timeout cancelled the request token, Npgsql sent a cancel request and the backend stopped waiting while our
        // lock is still held: the query was cancelled in the database, not just abandoned by the client.
        Assert.True(await WaitForAsync(() => CountBlockedAsync(monitor), n => n == 0, TimeSpan.FromSeconds(10)), "the blocked query was not cancelled in PostgreSQL");
        await tx.RollbackAsync();
    }

    private static async Task<long> CountBlockedAsync(Npgsql.NpgsqlConnection connection)
    {
        await using var cmd = new Npgsql.NpgsqlCommand(
            "SELECT count(*) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid() AND wait_event_type = 'Lock' AND state = 'active'",
            connection);
        return (long)(await cmd.ExecuteScalarAsync())!;
    }

    private static async Task<bool> WaitForAsync(Func<Task<long>> probe, Func<long, bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (condition(await probe()))
            {
                return true;
            }

            await Task.Delay(100);
        }

        return false;
    }
}
