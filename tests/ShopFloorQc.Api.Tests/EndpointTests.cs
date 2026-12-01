using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ShopFloorQc.Storage;

namespace ShopFloorQc.Api.Tests;

public class EndpointTests : IAsyncLifetime
{
    private ApiFactory _factory = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _factory = new ApiFactory(await TestData.SeededAsync());
        _client = _factory.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _factory.DisposeAsync();
    }

    private async Task<JsonElement> GetJson(string url, HttpStatusCode expected = HttpStatusCode.OK, string mediaType = "application/json")
    {
        using var response = await _client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{url}: expected {expected}, got {response.StatusCode}: {body}");
        Assert.Equal(mediaType, response.Content.Headers.ContentType?.MediaType);
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    [Fact]
    public async Task Devices_ListsStatusAndCharacteristics_IncludingDevicesWithoutStatus()
    {
        var devices = await GetJson("/api/v1/devices");

        Assert.Equal(new[] { "lathe-02", "mill-03", "press-01" }, devices.EnumerateArray().Select(d => d.GetProperty("device").GetString()));
        var press = devices[2];
        Assert.Equal("Connected", press.GetProperty("state").GetString());
        Assert.Equal("bore", press.GetProperty("characteristics")[0].GetString());
        Assert.Equal("Unknown", devices[0].GetProperty("state").GetString()); // data but no status record
        Assert.Equal(7, devices[1].GetProperty("consecutiveFailures").GetInt32());
    }

    [Fact]
    public async Task Characteristics_ForDevice_And404ForUnknownDevice()
    {
        var list = await GetJson("/api/v1/devices/press-01/characteristics");
        Assert.Equal(31, list[0].GetProperty("measurementCount").GetInt64());

        Assert.Equal(0, (await GetJson("/api/v1/devices/mill-03/characteristics")).GetArrayLength()); // known device, no data yet

        var missing = await GetJson("/api/v1/devices/nope/characteristics", HttpStatusCode.NotFound, "application/problem+json");
        Assert.Equal(404, missing.GetProperty("status").GetInt32());
        Assert.Contains("nope", missing.GetProperty("detail").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Measurements_LimitAndWindow_ReturnMostRecentOldestFirst()
    {
        var last5 = await GetJson("/api/v1/devices/press-01/characteristics/bore/measurements?limit=5");
        Assert.Equal(5, last5.GetArrayLength());
        Assert.Equal(26.0, last5[4].GetProperty("value").GetDouble());
        Assert.True(last5[0].GetProperty("timestamp").GetDateTimeOffset() < last5[4].GetProperty("timestamp").GetDateTimeOffset());

        var from = Uri.EscapeDataString(TestData.T0.AddSeconds(10).ToString("O"));
        var to = Uri.EscapeDataString(TestData.T0.AddSeconds(15).ToString("O"));
        var window = await GetJson($"/api/v1/devices/press-01/characteristics/bore/measurements?from={from}&to={to}");
        Assert.Equal(5, window.GetArrayLength()); // seconds 10..14, 'to' exclusive
    }

    [Theory]
    [InlineData("/api/v1/devices/press-01/characteristics/bore/measurements?limit=0", "limit")]
    [InlineData("/api/v1/devices/press-01/characteristics/bore/measurements?limit=5001", "limit")]
    [InlineData("/api/v1/devices/press-01/characteristics/bore/measurements?from=2026-11-24T09:00:00Z&to=2026-11-24T08:00:00Z", "from")]
    [InlineData("/api/v1/devices/bad%20name/characteristics/bore/measurements", "device")]
    [InlineData("/api/v1/devices/press-01/characteristics/..%2Fetc/chart", "characteristic")]
    [InlineData("/api/v1/violations?characteristic=bore", "characteristic")]
    [InlineData("/api/v1/violations?limit=1001", "limit")]
    [InlineData("/api/v1/devices/press-01%0A/characteristics", "device")]
    [InlineData("/api/v1/devices/press-01/characteristics/bore%0A/chart", "characteristic")]
    [InlineData("/api/v1/violations?device=press-01%0A", "device")]
    [InlineData("/api/v1/violations?device=press-01&characteristic=bore%0D%0A", "characteristic")]
    [InlineData("/api/v1/alerts?limit=1001", "limit")]
    [InlineData("/api/v1/alerts?device=press-01%0A", "device")]
    [InlineData("/api/v1/alerts?state=closed", "state")]
    public async Task InvalidInput_Returns400ValidationProblem(string url, string field)
    {
        var problem = await GetJson(url, HttpStatusCode.BadRequest, "application/problem+json");

        Assert.Equal(400, problem.GetProperty("status").GetInt32());
        Assert.True(problem.GetProperty("errors").TryGetProperty(field, out _), problem.ToString());
    }

    [Fact]
    public async Task UnparsableQueryValue_Returns400Problem()
    {
        using var response = await _client.GetAsync("/api/v1/devices/press-01/characteristics/bore/measurements?from=yesterday");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Measurements_UnknownCharacteristic_Returns404()
        => await GetJson("/api/v1/devices/press-01/characteristics/nope/measurements", HttpStatusCode.NotFound, "application/problem+json");

    [Fact]
    public async Task Chart_WithFrozenLimits_FlagsOutlierWithRule1()
    {
        var chart = await GetJson("/api/v1/devices/press-01/characteristics/bore/chart");

        Assert.Equal("out-of-control", chart.GetProperty("status").GetString());
        Assert.Equal("frozen", chart.GetProperty("limits").GetProperty("source").GetString());
        var points = chart.GetProperty("points");
        Assert.Equal(31, points.GetArrayLength());
        Assert.Contains(1, points[30].GetProperty("rules").EnumerateArray().Select(r => r.GetInt32()));
        Assert.Equal(JsonValueKind.Null, points[0].GetProperty("movingRange").ValueKind);
        Assert.Equal(0.98, points[30].GetProperty("movingRange").GetDouble(), 9);
    }

    [Fact]
    public async Task Chart_WithoutLimitsAndFewPoints_IsBaselinePending()
    {
        var chart = await GetJson("/api/v1/devices/lathe-02/characteristics/od/chart");

        Assert.Equal("baseline-pending", chart.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, chart.GetProperty("limits").ValueKind);
        Assert.Equal(5, chart.GetProperty("points").GetArrayLength());
    }

    [Fact]
    public async Task Violations_FilterAndNewestFirst()
    {
        var all = await GetJson("/api/v1/violations");
        Assert.Equal(new[] { 1, 2, 4 }, all.EnumerateArray().Select(v => v.GetProperty("rule").GetInt32()));
        Assert.Equal("Rule1BeyondThreeSigma", all[0].GetProperty("ruleName").GetString());

        var press = await GetJson("/api/v1/violations?device=press-01&characteristic=bore&limit=1");
        Assert.Single(press.EnumerateArray());
        Assert.Equal(1, press[0].GetProperty("rule").GetInt32());
    }

    [Fact]
    public async Task UnknownRoute_Returns404ProblemDetails()
        => await GetJson("/api/v1/nothing-here", HttpStatusCode.NotFound, "application/problem+json");

    [Fact]
    public async Task SecurityHeaders_ArePresent()
    {
        using var response = await _client.GetAsync("/api/v1/devices");

        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("DENY", response.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
    }

    [Fact]
    public async Task OpenApiDocument_ListsAllEndpoints_InDevelopment()
    {
        var doc = await GetJson("/openapi/v1.json");
        var paths = doc.GetProperty("paths").EnumerateObject().Select(p => p.Name).ToArray();

        Assert.Contains("/api/v1/devices", paths);
        Assert.Contains("/api/v1/devices/{device}/characteristics/{characteristic}/chart", paths);
        Assert.Contains("/api/v1/violations", paths);
        Assert.Contains("/api/v1/alerts", paths);
        Assert.Contains("/api/v1/alerts/{id}/acknowledge", paths);
    }

    [Fact]
    public async Task ReadOnly_PostIsNotAllowed()
    {
        using var response = await _client.PostAsJsonAsync("/api/v1/devices", new { device = "x" });

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }
}
