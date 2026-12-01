using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using ShopFloorQc.Storage;
using static ShopFloorQc.Api.ApiAuthentication;

namespace ShopFloorQc.Api.Tests;

public class AlertTests
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public void IssuerAndSubject_ReadsIssAndSub_AndIgnoresPlaceholderIssuer()
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("sub", "qe-1", ClaimValueTypes.String, TestJwt.Issuer),
            new Claim("iss", TestJwt.Issuer),
        ], authenticationType: "Bearer"));
        Assert.Equal($"{TestJwt.Issuer}|qe-1", TokenIdentity.IssuerAndSubject(user));

        var local = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, "x")], "Bearer"));
        Assert.Null(TokenIdentity.IssuerAndSubject(local));
        Assert.Null(TokenIdentity.IssuerAndSubject(new ClaimsPrincipal()));

        var nameidOnly = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim("nameid", "evil", ClaimValueTypes.String, TestJwt.Issuer),
            new Claim(ClaimTypes.NameIdentifier, "evil", ClaimValueTypes.String, TestJwt.Issuer),
            new Claim("iss", TestJwt.Issuer),
        ], authenticationType: "Bearer"));
        Assert.Null(TokenIdentity.IssuerAndSubject(nameidOnly));
    }

    [Fact]
    public async Task ListAndAcknowledge_RequireAToken()
    {
        await using var factory = new ApiFactory(await TestData.SeededAsync(), clientRole: null);
        using var client = factory.CreateClient();

        using var list = await client.GetAsync("/api/v1/alerts");
        using var ack = await client.PostAsJsonAsync("/api/v1/alerts/1/acknowledge", new { note = "x" });

        Assert.Equal(HttpStatusCode.Unauthorized, list.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, ack.StatusCode);
        Assert.Equal("application/problem+json", list.Content.Headers.ContentType?.MediaType);
        Assert.Equal("application/problem+json", ack.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Viewer_CanList_ButCannotAcknowledge()
    {
        var store = await TestData.SeededAsync();
        await using var factory = new ApiFactory(store, clientRole: Roles.Viewer);
        using var client = factory.CreateClient();

        using var list = await client.GetAsync("/api/v1/alerts");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        var alerts = await list.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Equal(3, alerts.GetArrayLength());
        Assert.Equal("High", alerts[0].GetProperty("severity").GetString()); // rule 1, newest
        Assert.Equal(AlertStates.Open, alerts[0].GetProperty("state").GetString());

        var id = alerts[0].GetProperty("id").GetInt64();
        using var ack = await client.PostAsJsonAsync($"/api/v1/alerts/{id}/acknowledge", new { note = "no" });
        Assert.Equal(HttpStatusCode.Forbidden, ack.StatusCode);
        Assert.Equal("application/problem+json", ack.Content.Headers.ContentType?.MediaType);
        Assert.Equal(AlertStates.Open, (await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).First(a => a.Id == id).State);
    }

    [Theory]
    [InlineData(Roles.QualityEngineer)]
    [InlineData(Roles.Admin)]
    public async Task QualityEngineerAndAdmin_CanAcknowledge_UsingTokenIdentity(string role)
    {
        var store = await TestData.SeededAsync();
        await using var factory = new ApiFactory(store, clientRole: null);
        using var client = factory.CreateClient();
        var token = TestJwt.Create([role], subject: "engineer-7");
        var id = (await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Single(a => a.Rule == 1).Id;

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/alerts/{id}/acknowledge")
        {
            Content = JsonContent.Create(new { note = "looks real", acknowledgedBy = "attacker|spoof", acknowledgedAt = "1999-01-01T00:00:00Z" }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Equal(AlertStates.Acknowledged, body.GetProperty("state").GetString());
        Assert.Equal($"{TestJwt.Issuer}|engineer-7", body.GetProperty("acknowledgedBy").GetString());
        Assert.Equal("looks real", body.GetProperty("note").GetString());
        Assert.NotEqual(1999, body.GetProperty("acknowledgedAt").GetDateTimeOffset().Year);

        var stored = (await store.ListAlertsAsync(AlertStates.Acknowledged, null, new QueryWindow(null, null, 10), default)).Single();
        Assert.Equal($"{TestJwt.Issuer}|engineer-7", stored.AcknowledgedBy);
        Assert.Equal("looks real", stored.Note);
    }

    [Fact]
    public async Task Acknowledge_IsIdempotent_AndKeepsTheOriginalAck()
    {
        var store = await TestData.SeededAsync();
        await using var factory = new ApiFactory(store, clientRole: null);
        using var client = factory.CreateClient();
        var id = (await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Single(a => a.Rule == 1).Id;

        async Task<JsonElement> Ack(string subject, string note)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/alerts/{id}/acknowledge")
            {
                Content = JsonContent.Create(new { note }),
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", TestJwt.Create([Roles.QualityEngineer], subject: subject));
            using var response = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<JsonElement>(Json)).Clone();
        }

        var first = await Ack("first", "original");
        var second = await Ack("second", "should not stick");
        Assert.Equal(first.GetProperty("acknowledgedBy").GetString(), second.GetProperty("acknowledgedBy").GetString());
        Assert.Equal("original", second.GetProperty("note").GetString());
        Assert.Equal($"{TestJwt.Issuer}|first", second.GetProperty("acknowledgedBy").GetString());
        Assert.Equal(first.GetProperty("acknowledgedAt").GetDateTimeOffset(), second.GetProperty("acknowledgedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Acknowledge_UnknownId_Returns404ProblemDetails()
    {
        await using var factory = new ApiFactory(await TestData.SeededAsync(), clientRole: Roles.QualityEngineer);
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync("/api/v1/alerts/999999/acknowledge", new { });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(404, doc.RootElement.GetProperty("status").GetInt32());
    }

    [Fact]
    public async Task Acknowledge_OverlongNote_Returns400()
    {
        var store = await TestData.SeededAsync();
        await using var factory = new ApiFactory(store, clientRole: Roles.QualityEngineer);
        using var client = factory.CreateClient();
        var id = (await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 1), default))[0].Id;

        using var response = await client.PostAsJsonAsync($"/api/v1/alerts/{id}/acknowledge", new { note = new string('x', AlertFieldLimits.NoteMaxLength + 1) });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.True(problem.GetProperty("errors").TryGetProperty("note", out _));
    }

    [Fact]
    public async Task List_FiltersByStateDeviceAndWindow()
    {
        var store = await TestData.SeededAsync();
        var high = (await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Single(a => a.Rule == 1);
        await store.AcknowledgeAlertAsync(high.Id, "iss|qe", null, TestData.T0.AddMinutes(1), default);
        await using var factory = new ApiFactory(store, clientRole: Roles.Viewer);
        using var client = factory.CreateClient();

        var open = await client.GetFromJsonAsync<JsonElement>("/api/v1/alerts?state=Open");
        Assert.Equal(new[] { 2, 4 }, open.EnumerateArray().Select(a => a.GetProperty("rule").GetInt32()));

        var press = await client.GetFromJsonAsync<JsonElement>("/api/v1/alerts?device=press-01");
        Assert.Equal(new[] { 1, 4 }, press.EnumerateArray().Select(a => a.GetProperty("rule").GetInt32()));

        var from = Uri.EscapeDataString(TestData.T0.AddSeconds(21).ToString("O"));
        var to = Uri.EscapeDataString(TestData.T0.AddSeconds(26).ToString("O"));
        var window = await client.GetFromJsonAsync<JsonElement>($"/api/v1/alerts?from={from}&to={to}");
        Assert.Equal(2, Assert.Single(window.EnumerateArray()).GetProperty("rule").GetInt32()); // lathe at +25s

        using var bad = await client.GetAsync("/api/v1/alerts?state=closed");
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        var problem = await bad.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.True(problem.GetProperty("errors").TryGetProperty("state", out _));
    }

    [Fact]
    public async Task Acknowledge_EmptyBody_IsAllowed()
    {
        var store = await TestData.SeededAsync();
        await using var factory = new ApiFactory(store, clientRole: Roles.QualityEngineer);
        using var client = factory.CreateClient();
        var id = (await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Single(a => a.Rule == 1).Id;

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/alerts/{id}/acknowledge")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Equal(JsonValueKind.Null, body.GetProperty("note").ValueKind);
        Assert.Equal($"{TestJwt.Issuer}|test-user", body.GetProperty("acknowledgedBy").GetString());
    }

    [Theory]
    [InlineData("{\"note\":\"abc\\u0000def\"}")]
    [InlineData("{\"note\":\"\\u0000\"}")]
    [InlineData("{\"note\":\"bell\\u0007\"}")]
    [InlineData("{\"note\":\"\\u202e\"}")]
    public async Task Acknowledge_NoteWithControlCharacters_Returns400(string json)
    {
        var store = await TestData.SeededAsync();
        await using var factory = new ApiFactory(store, clientRole: Roles.QualityEngineer);
        using var client = factory.CreateClient();
        var id = (await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Single(a => a.Rule == 1).Id;

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/alerts/{id}/acknowledge")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.True(problem.GetProperty("errors").TryGetProperty("note", out _));
        Assert.Equal(AlertStates.Open, (await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Single(a => a.Id == id).State);
    }

    [Fact]
    public async Task Acknowledge_OverlongAcknowledgedBy_Returns400()
    {
        var store = await TestData.SeededAsync();
        await using var factory = new ApiFactory(store, clientRole: null);
        using var client = factory.CreateClient();
        var id = (await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Single(a => a.Rule == 1).Id;
        var token = TestJwt.Create([Roles.QualityEngineer], subject: new string('s', AlertFieldLimits.AcknowledgedByMaxLength));

        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/alerts/{id}/acknowledge")
        {
            Content = new StringContent("{}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.True(problem.GetProperty("errors").TryGetProperty("acknowledgedBy", out _));
        Assert.Equal(AlertStates.Open, (await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Single(a => a.Id == id).State);
    }

    [Fact]
    public async Task Acknowledge_TruncatesAcknowledgedAtToMicroseconds()
    {
        var store = await TestData.SeededAsync();
        var clock = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(
            new DateTimeOffset(2026, 12, 1, 13, 20, 58, 198, TimeSpan.Zero).AddTicks(1));
        await using var factory = new ApiFactory(store, clientRole: Roles.QualityEngineer, clock: clock);
        using var client = factory.CreateClient();
        var id = (await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Single(a => a.Rule == 1).Id;

        using var first = await client.PostAsJsonAsync($"/api/v1/alerts/{id}/acknowledge", new { note = "first" });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var body = await first.Content.ReadFromJsonAsync<JsonElement>(Json);
        var at = body.GetProperty("acknowledgedAt").GetDateTimeOffset();
        Assert.Equal(0, at.Ticks % 10);
        Assert.Equal(AlertFieldLimits.TruncateToMicroseconds(clock.GetUtcNow()), at.ToUniversalTime());

        using var second = await client.PostAsJsonAsync($"/api/v1/alerts/{id}/acknowledge", new { note = "ignored" });
        var again = await second.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Equal(body.GetProperty("acknowledgedAt").GetString(), again.GetProperty("acknowledgedAt").GetString());
        Assert.Equal("first", again.GetProperty("note").GetString());
    }

    [Fact]
    public async Task Acknowledge_IsRateLimited()
    {
        var store = await TestData.SeededAsync();
        await using var factory = new ApiFactory(
            store,
            environment: "Production",
            settings: new Dictionary<string, string>
            {
                ["Api:RateLimitPermits"] = "3",
                ["Api:RateLimitWindowSeconds"] = "60",
            },
            clientRole: Roles.QualityEngineer,
            rateLimitClock: new Microsoft.Extensions.Time.Testing.FakeTimeProvider(DateTimeOffset.UnixEpoch));
        using var client = factory.CreateClient();
        var id = (await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Single(a => a.Rule == 1).Id;

        for (var i = 0; i < 3; i++)
        {
            using var ok = await client.PostAsJsonAsync($"/api/v1/alerts/{id}/acknowledge", new { });
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var limited = await client.PostAsJsonAsync($"/api/v1/alerts/{id}/acknowledge", new { });
        Assert.Equal((HttpStatusCode)429, limited.StatusCode);
        Assert.Equal("application/problem+json", limited.Content.Headers.ContentType?.MediaType);
        Assert.False(string.IsNullOrEmpty(limited.Headers.GetValues("Retry-After").Single()));
        var problem = await limited.Content.ReadFromJsonAsync<JsonElement>(Json);
        Assert.Equal(429, problem.GetProperty("status").GetInt32());
    }
}
