using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.Extensions.Logging;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using ShopFloorQc.Storage;
using static ShopFloorQc.Api.ApiAuthentication;

namespace ShopFloorQc.Api.Tests;

/// <summary>Same-origin session cookies, CSRF, and token-exchange login (#20).</summary>
public class SessionTests
{
    private const string AllowedOrigin = "http://localhost";
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    private static readonly Dictionary<string, string> LoginEnabled = new()
    {
        ["Authentication:Session:AllowSessionLogin"] = "true",
        ["Authentication:Session:CookieSecure"] = "false",
        ["Authentication:Session:AllowInsecureCookies"] = "true",
        ["Authentication:Session:AllowedOrigins:0"] = AllowedOrigin,
    };

    private static ApiFactory Factory(IQcStore? store = null, string environment = "Production", IReadOnlyDictionary<string, string>? settings = null) =>
        new(store ?? new InMemoryQcStore(), environment, settings, clientRole: null);

    private static ApiFactory LoginFactory(IQcStore? store = null, IReadOnlyDictionary<string, string>? extra = null)
    {
        var settings = new Dictionary<string, string>(LoginEnabled);
        if (extra is not null)
        {
            foreach (var (key, value) in extra)
            {
                settings[key] = value;
            }
        }

        return Factory(store, environment: SessionOptions.DemoEnvironmentName, settings: settings);
    }

    private static string SessionCookieValue(string setCookie)
    {
        var pair = setCookie.Split(';', 2)[0];
        var prefix = SessionOptions.SessionCookieName + "=";
        Assert.StartsWith(prefix, pair, StringComparison.OrdinalIgnoreCase);
        return pair[prefix.Length..];
    }

    private static HttpClient Client(ApiFactory factory) =>
        factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = true, AllowAutoRedirect = false });

    private static HttpRequestMessage LoginMessage(string token, string? origin = AllowedOrigin)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/session") { Content = JsonContent.Create(new { token }) };
        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        return request;
    }

    private static HttpRequestMessage AckMessage(long id, string? csrf, string? origin = AllowedOrigin, string? secFetchSite = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/alerts/{id}/acknowledge") { Content = JsonContent.Create(new { }) };
        if (origin is not null)
        {
            request.Headers.TryAddWithoutValidation("Origin", origin);
        }

        if (csrf is not null)
        {
            request.Headers.TryAddWithoutValidation(SessionOptions.CsrfHeaderName, csrf);
        }

        if (secFetchSite is not null)
        {
            request.Headers.TryAddWithoutValidation("Sec-Fetch-Site", secFetchSite);
        }

        return request;
    }

    private static List<string> SetCookies(HttpResponseMessage response)
    {
        var values = new List<string>();
        if (response.Headers.TryGetValues("Set-Cookie", out var headers))
        {
            values.AddRange(headers);
        }

        return values;
    }

    private static string CookieLine(HttpResponseMessage response, string name) =>
        Assert.Single(SetCookies(response), c => c.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase));

    private static bool HasFlag(string cookie, string flag) =>
        cookie.Split(';').Select(p => p.Trim()).Any(p => p.Equals(flag, StringComparison.OrdinalIgnoreCase));

    private static async Task<string> CsrfFromBody(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("csrfToken").GetString()!;
    }

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal((int)status, doc.RootElement.GetProperty("status").GetInt32());
    }

    private static async Task<InMemoryQcStore> StoreWithAlert()
    {
        var store = new InMemoryQcStore();
        await store.AddViolationsAsync([new ViolationRecord("press-01", "bore", 1, 26, T0)], default);
        return store;
    }

    [Fact]
    public void TokenLogin_IsDisabledByDefault()
    {
        Assert.False(new SessionOptions().AllowSessionLogin);
        Assert.False(SessionOptions.SessionLoginEnabled(new SessionOptions()));
        Assert.Equal(SameSiteMode.Strict, new SessionOptions().CookieSameSite);
        Assert.Null(new SessionOptions().CookieSecure);
        Assert.False(new SessionOptions().AllowInsecureCookies);
        Assert.Equal(SessionOptions.MaxLifetimeMinutes, new SessionOptions().LifetimeMinutes);
        Assert.Equal(15, SessionOptions.MaxLifetimeMinutes);
        Assert.True(SessionOptions.EffectiveCookieSecure(new SessionOptions(), new HostEnvironment("Production")));
        Assert.False(SessionOptions.EffectiveCookieSecure(new SessionOptions(), new HostEnvironment("Development")));
        Assert.True(SessionOptions.IsDemo(new HostEnvironment("Demo")));
        Assert.False(SessionOptions.IsDemo(new HostEnvironment("Production")));
    }

    [Fact]
    public async Task Production_Login_IsDisabledUnlessConfigured()
    {
        await using var factory = Factory();
        using var client = Client(factory);
        using var response = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.QualityEngineer])));
        await AssertProblem(response, HttpStatusCode.NotFound);
        Assert.DoesNotContain(SetCookies(response), c => c.StartsWith(SessionOptions.SessionCookieName + "=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Login_SetsHttpOnlySessionCookie_AndCookieAuthWorks()
    {
        var store = await StoreWithAlert();
        await using var factory = LoginFactory(store);
        using var client = Client(factory);
        var token = TestJwt.Create([Roles.QualityEngineer], expires: DateTime.UtcNow.AddMinutes(15));

        using var login = await client.SendAsync(LoginMessage(token));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var sessionCookie = CookieLine(login, SessionOptions.SessionCookieName);
        var csrfCookie = CookieLine(login, SessionOptions.CsrfCookieName);
        Assert.True(HasFlag(sessionCookie, "httponly"));
        Assert.False(HasFlag(csrfCookie, "httponly"));
        Assert.True(HasFlag(sessionCookie, "samesite=strict"));
        Assert.True(HasFlag(csrfCookie, "samesite=strict"));
        Assert.Contains("path=/api", sessionCookie, StringComparison.OrdinalIgnoreCase);
        Assert.False(HasFlag(sessionCookie, "secure")); // CookieSecure=false for the functional client
        Assert.False(HasFlag(sessionCookie, "domain=")); // host-only: no Domain attribute
        Assert.DoesNotContain("; domain=", sessionCookie, StringComparison.OrdinalIgnoreCase);
        Assert.NotEqual(token, SessionCookieValue(sessionCookie));
        var body = await login.Content.ReadAsStringAsync();
        Assert.DoesNotContain(token, body, StringComparison.Ordinal);
        Assert.DoesNotContain(SessionCookieValue(sessionCookie), body, StringComparison.Ordinal);
        var csrf = await CsrfFromBody(login);

        using var list = await client.GetAsync("/api/v1/alerts");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);

        var id = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Id;
        using var ack = await client.SendAsync(AckMessage(id, csrf));
        Assert.Equal(HttpStatusCode.OK, ack.StatusCode);
        var acknowledged = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default));
        Assert.Equal(AlertStates.Acknowledged, acknowledged.State);
        Assert.StartsWith(TestJwt.Issuer + "|", acknowledged.AcknowledgedBy, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Production_DefaultCookie_IsSecure_HttpOnly_AndSameSiteStrict()
    {
        await using var factory = Factory(settings: new Dictionary<string, string>
        {
            ["Authentication:Session:AllowSessionLogin"] = "true",
            ["Authentication:Session:AllowedOrigins:0"] = AllowedOrigin,
        });
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.Viewer])));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var sessionCookie = CookieLine(login, SessionOptions.SessionCookieName);
        Assert.True(HasFlag(sessionCookie, "secure"));
        Assert.True(HasFlag(sessionCookie, "httponly"));
        Assert.True(HasFlag(sessionCookie, "samesite=strict"));
    }

    [Fact]
    public async Task Development_DefaultCookie_IsNotSecure()
    {
        await using var factory = Factory(environment: "Development", settings: new Dictionary<string, string>
        {
            ["Authentication:Session:AllowedOrigins:0"] = AllowedOrigin,
        });
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.Viewer])));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var sessionCookie = CookieLine(login, SessionOptions.SessionCookieName);
        Assert.True(HasFlag(sessionCookie, "httponly"));
        Assert.False(HasFlag(sessionCookie, "secure"));
        Assert.True(HasFlag(sessionCookie, "samesite=strict"));
    }

    [Fact]
    public async Task CookieAcknowledge_WithoutOrWithBadCsrf_Returns403()
    {
        var store = await StoreWithAlert();
        await using var factory = LoginFactory(store);
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.QualityEngineer])));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var csrf = await CsrfFromBody(login);
        var id = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Id;

        using var missing = await client.SendAsync(AckMessage(id, csrf: null));
        await AssertProblem(missing, HttpStatusCode.Forbidden);

        using var bad = await client.SendAsync(AckMessage(id, "not-the-token"));
        await AssertProblem(bad, HttpStatusCode.Forbidden);

        var stillOpen = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default));
        Assert.Equal(AlertStates.Open, stillOpen.State);
    }

    [Fact]
    public async Task CookieAcknowledge_CrossSiteOrigin_IsRejected()
    {
        var store = await StoreWithAlert();
        await using var factory = LoginFactory(store);
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.QualityEngineer])));
        var csrf = await CsrfFromBody(login);
        var id = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Id;

        using var evil = await client.SendAsync(AckMessage(id, csrf, origin: "https://evil.example"));
        await AssertProblem(evil, HttpStatusCode.Forbidden);

        using var crossSite = await client.SendAsync(AckMessage(id, csrf, origin: AllowedOrigin, secFetchSite: "cross-site"));
        await AssertProblem(crossSite, HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Bearer_StillWorks_WithoutCsrf()
    {
        var store = await StoreWithAlert();
        await using var factory = LoginFactory(store);
        using var client = Client(factory);
        var token = TestJwt.Create([Roles.QualityEngineer]);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/alerts/1/acknowledge") { Content = JsonContent.Create(new { }) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task DummyBearerHeader_DoesNotFallBackToCookie_WithoutCsrf()
    {
        var store = await StoreWithAlert();
        await using var factory = LoginFactory(store);
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.QualityEngineer])));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var id = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Id;

        using var request = AckMessage(id, csrf: null);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "not-a-token");
        using var response = await client.SendAsync(request);
        await AssertProblem(response, HttpStatusCode.Unauthorized);
        Assert.Equal(AlertStates.Open, Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).State);
    }

    [Fact]
    public async Task Logout_ClearsCookies_AndSessionIsGone()
    {
        await using var factory = LoginFactory();
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.Viewer])));
        var csrf = await CsrfFromBody(login);
        using var before = await client.GetAsync("/api/v1/devices");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);

        using var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/session/logout") { Content = JsonContent.Create(new { }) };
        logoutRequest.Headers.TryAddWithoutValidation("Origin", AllowedOrigin);
        logoutRequest.Headers.TryAddWithoutValidation(SessionOptions.CsrfHeaderName, csrf);
        using var logout = await client.SendAsync(logoutRequest);
        Assert.Equal(HttpStatusCode.OK, logout.StatusCode);
        var cleared = CookieLine(logout, SessionOptions.SessionCookieName);
        Assert.True(HasFlag(cleared, "httponly"));
        Assert.Contains("max-age=0", cleared, StringComparison.OrdinalIgnoreCase);

        using var after = await client.GetAsync("/api/v1/devices");
        await AssertProblem(after, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Login_ExpiredToken_IsRejected_AndCookieMaxAgeMatchesExpiry()
    {
        await using var factory = LoginFactory();
        using var client = Client(factory);

        using var expired = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.Viewer], expires: DateTime.UtcNow.AddMinutes(-5))));
        await AssertProblem(expired, HttpStatusCode.Unauthorized);
        Assert.DoesNotContain(SetCookies(expired), c => c.StartsWith(SessionOptions.SessionCookieName + "=", StringComparison.OrdinalIgnoreCase));

        var expires = DateTime.UtcNow.AddMinutes(20);
        using var login = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.Viewer], expires: expires)));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = CookieLine(login, SessionOptions.SessionCookieName);
        var maxAge = cookie.Split(';').Select(p => p.Trim()).First(p => p.StartsWith("max-age=", StringComparison.OrdinalIgnoreCase));
        var seconds = int.Parse(maxAge["max-age=".Length..], System.Globalization.CultureInfo.InvariantCulture);
        // The presented JWT expires in 20 minutes; the session token is capped at the default 15.
        Assert.InRange(seconds, 14 * 60 - 30, 15 * 60 + 30);
    }

    [Fact]
    public async Task GetSession_ReportsAuthentication_WithoutTheToken()
    {
        await using var factory = LoginFactory();
        using var client = Client(factory);
        using var anonymous = await client.GetAsync("/api/v1/session");
        Assert.Equal(HttpStatusCode.OK, anonymous.StatusCode);
        using (var doc = JsonDocument.Parse(await anonymous.Content.ReadAsStringAsync()))
        {
            Assert.False(doc.RootElement.GetProperty("authenticated").GetBoolean());
        }

        var token = TestJwt.Create([Roles.Viewer]);
        using var login = await client.SendAsync(LoginMessage(token));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var loginCsrf = await CsrfFromBody(login);
        using var session = await client.GetAsync("/api/v1/session");
        var json = await session.Content.ReadAsStringAsync();
        Assert.DoesNotContain(token, json, StringComparison.Ordinal);
        Assert.DoesNotContain(SessionCookieValue(CookieLine(login, SessionOptions.SessionCookieName)), json, StringComparison.Ordinal);
        using var body = JsonDocument.Parse(json);
        Assert.True(body.RootElement.GetProperty("authenticated").GetBoolean());
        Assert.Equal(Roles.Viewer, body.RootElement.GetProperty("role").GetString());
        Assert.Equal(loginCsrf, body.RootElement.GetProperty("csrfToken").GetString());
    }

    [Fact]
    public async Task GetSession_ReturnsCsrf_AndAcknowledgeWorksAfterReload()
    {
        var store = await StoreWithAlert();
        await using var factory = LoginFactory(store);
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.QualityEngineer])));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var id = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Id;

        // Reload: the CSRF token from the login body is discarded; only the Path=/api cookies remain.
        using var session = await client.GetAsync("/api/v1/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        var csrf = await CsrfFromBody(session);
        Assert.False(string.IsNullOrEmpty(csrf));

        using var ack = await client.SendAsync(AckMessage(id, csrf));
        Assert.Equal(HttpStatusCode.OK, ack.StatusCode);
        Assert.Equal(AlertStates.Acknowledged, Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).State);
    }

    [Fact]
    public async Task CookieAcknowledge_UnboundCsrfPair_Returns403()
    {
        var store = await StoreWithAlert();
        await using var factory = LoginFactory(store);
        using var loginClient = Client(factory);
        using var login = await loginClient.SendAsync(LoginMessage(TestJwt.Create([Roles.QualityEngineer])));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var sessionValue = SessionCookieValue(CookieLine(login, SessionOptions.SessionCookieName));
        var id = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Id;

        using var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        const string planted = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
        using var request = AckMessage(id, planted);
        request.Headers.TryAddWithoutValidation("Cookie", $"{SessionOptions.SessionCookieName}={sessionValue}; {SessionOptions.CsrfCookieName}={planted}");
        using var response = await client.SendAsync(request);
        await AssertProblem(response, HttpStatusCode.Forbidden);
        Assert.Equal(AlertStates.Open, Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).State);
    }

    [Fact]
    public async Task Login_HonorsConfiguredLifetimeMinutes()
    {
        await using var factory = LoginFactory(extra: new Dictionary<string, string> { ["Authentication:Session:LifetimeMinutes"] = "5" });
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.Viewer], expires: DateTime.UtcNow.AddMinutes(20))));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = CookieLine(login, SessionOptions.SessionCookieName);
        var maxAge = cookie.Split(';').Select(p => p.Trim()).First(p => p.StartsWith("max-age=", StringComparison.OrdinalIgnoreCase));
        var seconds = int.Parse(maxAge["max-age=".Length..], System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(seconds, 4 * 60 - 30, 5 * 60 + 30);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(16)]
    [InlineData(60)]
    public void LifetimeMinutes_OutsideRange_IsRejected(int minutes)
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            SessionOptions.EnsureValid(new SessionOptions { LifetimeMinutes = minutes }, new HostEnvironment("Development"), new CollectingLogger()));
        Assert.Contains("LifetimeMinutes", ex.Message, StringComparison.Ordinal);
        Assert.Contains("between", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void NonDevelopment_CookieSecureFalse_IsRejectedEvenWithOptIn(string environment)
    {
        var options = new SessionOptions { CookieSecure = false, AllowInsecureCookies = true };
        var ex = Assert.Throws<InvalidOperationException>(() =>
            SessionOptions.EnsureValid(options, new HostEnvironment(environment), new CollectingLogger()));
        Assert.Contains("must be Secure", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Demo_CookieSecureFalse_WithoutOptIn_IsRejected()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            SessionOptions.EnsureValid(new SessionOptions { CookieSecure = false }, new HostEnvironment("Demo"), new CollectingLogger()));
        Assert.Contains("must be Secure", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Demo_CookieSecureFalse_WithOptIn_LogsWarning()
    {
        var logger = new CollectingLogger();
        SessionOptions.EnsureValid(
            new SessionOptions { CookieSecure = false, AllowInsecureCookies = true },
            new HostEnvironment("Demo"),
            logger);
        Assert.Contains(logger.Messages, m => m.Contains("not Secure", StringComparison.Ordinal));
    }

    [Fact]
    public void Development_InsecureCookies_LogWarning()
    {
        var logger = new CollectingLogger();
        SessionOptions.EnsureValid(new SessionOptions(), new HostEnvironment("Development"), logger);
        Assert.Contains(logger.Messages, m => m.Contains("not Secure", StringComparison.Ordinal));
    }

    [Fact]
    public void Production_DefaultSecureCookies_DoNotWarn()
    {
        var logger = new CollectingLogger();
        SessionOptions.EnsureValid(new SessionOptions(), new HostEnvironment("Production"), logger);
        Assert.Empty(logger.Messages);
    }

    [Theory]
    [InlineData("Production")]
    [InlineData("Staging")]
    public void Host_NonDevelopment_CookieSecureFalse_RefusesToStart(string environment)
    {
        using var factory = Factory(
            environment: environment,
            settings: new Dictionary<string, string>
            {
                ["Authentication:Session:AllowSessionLogin"] = "true",
                ["Authentication:Session:CookieSecure"] = "false",
                ["Authentication:Session:AllowInsecureCookies"] = "true",
                ["Authentication:Session:AllowedOrigins:0"] = AllowedOrigin,
            });
        var ex = Record.Exception(() =>
        {
            using var client = Client(factory);
        });
        Assert.NotNull(ex);
        Assert.Contains("must be Secure", ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Host_LifetimeMinutesOutOfRange_RefusesToStart()
    {
        using var factory = LoginFactory(extra: new Dictionary<string, string> { ["Authentication:Session:LifetimeMinutes"] = "16" });
        var ex = Record.Exception(() =>
        {
            using var client = Client(factory);
        });
        Assert.NotNull(ex);
        Assert.Contains("LifetimeMinutes", ex.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Login_CrossSiteOrigin_IsRejected()
    {
        await using var factory = LoginFactory();
        using var client = Client(factory);
        using var response = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.Viewer]), origin: "https://evil.example"));
        await AssertProblem(response, HttpStatusCode.Forbidden);
        Assert.DoesNotContain(SetCookies(response), c => c.StartsWith(SessionOptions.SessionCookieName + "=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Login_TokenWithoutSubOrIssuer_Returns401()
    {
        await using var factory = LoginFactory();
        using var client = Client(factory);

        using var noSub = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.QualityEngineer], withSubject: false)));
        await AssertProblem(noSub, HttpStatusCode.Unauthorized);
        Assert.DoesNotContain(SetCookies(noSub), c => c.StartsWith(SessionOptions.SessionCookieName + "=", StringComparison.OrdinalIgnoreCase));

        using var blankSub = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.QualityEngineer], subject: "  ")));
        await AssertProblem(blankSub, HttpStatusCode.Unauthorized);

        using var noIssuer = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.QualityEngineer], issuer: "")));
        await AssertProblem(noIssuer, HttpStatusCode.Unauthorized);

        using var blankIssuer = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.QualityEngineer], issuer: "  ")));
        await AssertProblem(blankIssuer, HttpStatusCode.Unauthorized);

        using var nameidOnly = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.QualityEngineer], withSubject: false, extraClaims: new Dictionary<string, object> { ["nameid"] = "evil" })));
        await AssertProblem(nameidOnly, HttpStatusCode.Unauthorized);
        Assert.DoesNotContain(SetCookies(nameidOnly), c => c.StartsWith(SessionOptions.SessionCookieName + "=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CookieAndBearer_TokenWithoutSubOrIssuer_Returns401()
    {
        await using var factory = LoginFactory();
        var noSub = TestJwt.Create([Roles.Viewer], withSubject: false);
        await AssertProblem(await CookieGet(factory, noSub), HttpStatusCode.Unauthorized);
        await AssertProblem(await BearerGet(factory, noSub), HttpStatusCode.Unauthorized);

        var noIssuer = TestJwt.Create([Roles.Viewer], issuer: "");
        await AssertProblem(await CookieGet(factory, noIssuer), HttpStatusCode.Unauthorized);
        await AssertProblem(await BearerGet(factory, noIssuer), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task NameIdOnlyToken_IsRejected_OnLoginCookieAndBearer()
    {
        await using var factory = LoginFactory();
        var token = TestJwt.Create([Roles.Viewer], withSubject: false, extraClaims: new Dictionary<string, object> { ["nameid"] = "evil" });
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(token));
        await AssertProblem(login, HttpStatusCode.Unauthorized);
        await AssertProblem(await CookieGet(factory, token), HttpStatusCode.Unauthorized);
        await AssertProblem(await BearerGet(factory, token), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Bearer_TokenWithoutSub_Returns401_OnRead()
    {
        await using var factory = LoginFactory();
        await AssertProblem(await BearerGet(factory, TestJwt.Create([Roles.Viewer], withSubject: false)), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Cookie_TokenWithExpIatLongerThanCap_IndependentOfNowPlusCap_IsRejected_ButBearerWorks()
    {
        await using var factory = LoginFactory();
        var now = DateTime.UtcNow;
        // exp is still within now+cap, so only the exp-iat check rejects the cookie.
        var token = TestJwt.Create(
            [Roles.Viewer],
            issuedAt: now.AddMinutes(-30),
            notBefore: now.AddMinutes(-30),
            expires: now.AddMinutes(5));
        await AssertProblem(await CookieGet(factory, token), HttpStatusCode.Unauthorized);
        using var bearer = await BearerGet(factory, token);
        Assert.Equal(HttpStatusCode.OK, bearer.StatusCode);
    }

    [Fact]
    public async Task Login_UsesConfiguredAudience_NotTheInputTokenAudience()
    {
        await using var factory = LoginFactory();
        using var client = Client(factory);
        var token = TestJwt.Create([Roles.Viewer], audiences: ["evil-aud", TestJwt.Audience]);
        using var login = await client.SendAsync(LoginMessage(token));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var sessionJwt = SessionCookieValue(CookieLine(login, SessionOptions.SessionCookieName));
        var issued = new JsonWebToken(sessionJwt);
        Assert.Equal([TestJwt.Audience], issued.Audiences);
        Assert.DoesNotContain("evil-aud", issued.Audiences);
        using var cookie = await CookieGet(factory, sessionJwt);
        Assert.Equal(HttpStatusCode.OK, cookie.StatusCode);
    }

    [Fact]
    public void Host_InvalidRoleClaimType_RefusesToStart()
    {
        foreach (var value in new[] { "", "  ", "http://schemas.microsoft.com/ws/2008/06/identity/claims/role", "role claim", "r/ole" })
        {
            using var factory = LoginFactory(extra: new Dictionary<string, string> { [ApiAuthentication.RoleClaimTypeKey] = value });
            var ex = Record.Exception(() =>
            {
                using var client = Client(factory);
            });
            Assert.NotNull(ex);
            Assert.Contains("RoleClaimType", ex.ToString(), StringComparison.Ordinal);
        }
    }

    /// <summary>
    /// Full list of refused <c>Authentication:RoleClaimType</c> values, pinned as literals (not read from
    /// <see cref="ApiAuthentication.ReservedRoleClaimTypes"/>).
    /// </summary>
    public static readonly string[] RefusedRoleClaimTypes =
    [
        "sub", "iss", "aud", "exp", "nbf", "iat", "jti",
        "name", "nameid", "unique_name", "email", "scope", "scp",
        "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/name",
        "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/nameidentifier",
        "http://schemas.xmlsoap.org/ws/2005/05/identity/claims/emailaddress",
        "http://schemas.microsoft.com/identity/claims/scope",
    ];

    public static TheoryData<string> ReservedRoleClaimTypeValues
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var name in RefusedRoleClaimTypes)
            {
                data.Add(name);
                data.Add(name.ToUpperInvariant());
                data.Add(" " + name + " ");
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(ReservedRoleClaimTypeValues))]
    public void ReservedRoleClaimType_IsReserved_AfterTrim(string value)
    {
        Assert.True(ApiAuthentication.IsReservedRoleClaimType(value.Trim()));
    }

    [Theory]
    [MemberData(nameof(ReservedRoleClaimTypeValues))]
    public void Host_ReservedRoleClaimType_RefusesToStart(string value)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ApiAuthentication.RoleClaimTypeKey] = value,
        }).Build();
        var ex = Assert.Throws<InvalidOperationException>(() => ApiAuthentication.EnsureRoleClaimType(config));
        Assert.Contains("RoleClaimType", ex.Message, StringComparison.Ordinal);
        if (ApiAuthentication.IsSimpleClaimName(value.Trim()))
        {
            Assert.Contains("reserved", ex.Message, StringComparison.OrdinalIgnoreCase);
        }

        using var factory = LoginFactory(extra: new Dictionary<string, string> { [ApiAuthentication.RoleClaimTypeKey] = value });
        var hostEx = Record.Exception(() =>
        {
            using var client = Client(factory);
        });
        Assert.NotNull(hostEx);
        Assert.Contains("RoleClaimType", hostEx.ToString(), StringComparison.Ordinal);
        if (ApiAuthentication.IsSimpleClaimName(value.Trim()))
        {
            Assert.Contains("reserved", hostEx.ToString(), StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Host_TrimmedNonReservedRoleClaimType_Starts()
    {
        using var factory = LoginFactory(extra: new Dictionary<string, string> { [ApiAuthentication.RoleClaimTypeKey] = "  roles  " });
        using var client = Client(factory);
        Assert.NotNull(client);
    }

    [Fact]
    public async Task UriRoleOnlyToken_Gets403_OnBearerAndOnSession()
    {
        var store = await StoreWithAlert();
        await using var factory = LoginFactory(store);
        var token = TestJwt.Create([Roles.QualityEngineer], roleClaimType: ClaimTypes.Role);
        await AssertProblem(await BearerGet(factory, token), HttpStatusCode.Forbidden);
        using var ackBearer = await BearerAck(factory, store, token);
        await AssertProblem(ackBearer, HttpStatusCode.Forbidden);

        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(token));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var loginBody = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.True(loginBody.RootElement.GetProperty("role").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            || string.IsNullOrEmpty(loginBody.RootElement.GetProperty("role").GetString()));
        var sessionJwt = SessionCookieValue(CookieLine(login, SessionOptions.SessionCookieName));
        var issued = new JsonWebToken(sessionJwt);
        Assert.False(issued.TryGetClaim("role", out var roleClaim) && !string.IsNullOrEmpty(roleClaim.Value));
        Assert.False(issued.TryGetClaim(ClaimTypes.Role, out var uriClaim) && !string.IsNullOrEmpty(uriClaim.Value));
        await AssertProblem(await CookieGet(factory, sessionJwt), HttpStatusCode.Forbidden);
        using var session = await CookieGet(factory, sessionJwt, "/api/v1/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        using var doc = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
        Assert.True(doc.RootElement.GetProperty("authenticated").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("role").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            || string.IsNullOrEmpty(doc.RootElement.GetProperty("role").GetString()));
        using var ackSession = await CookieAck(factory, store, sessionJwt, await CsrfFromBody(login));
        await AssertProblem(ackSession, HttpStatusCode.Forbidden);
        Assert.Equal(AlertStates.Open, Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).State);
    }

    [Fact]
    public async Task RolesOnlyToken_Gets403_WithDefaultRoleClaimType()
    {
        await using var factory = LoginFactory();
        var token = TestJwt.Create([Roles.Viewer], roleClaimType: "roles");
        await AssertProblem(await BearerGet(factory, token), HttpStatusCode.Forbidden);
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(token));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var sessionJwt = SessionCookieValue(CookieLine(login, SessionOptions.SessionCookieName));
        await AssertProblem(await CookieGet(factory, sessionJwt), HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task RolesToken_WorksOnBearerAndSession_WhenRoleClaimTypeIsRoles()
    {
        await using var factory = LoginFactory(extra: new Dictionary<string, string> { [ApiAuthentication.RoleClaimTypeKey] = "roles" });
        var token = TestJwt.Create([Roles.Viewer], roleClaimType: "roles");
        using var bearer = await BearerGet(factory, token);
        Assert.Equal(HttpStatusCode.OK, bearer.StatusCode);
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(token));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var loginBody = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.Equal(Roles.Viewer, loginBody.RootElement.GetProperty("role").GetString());
        var sessionJwt = SessionCookieValue(CookieLine(login, SessionOptions.SessionCookieName));
        var issued = new JsonWebToken(sessionJwt);
        Assert.True(issued.TryGetClaim("roles", out var rolesClaim));
        Assert.Equal(Roles.Viewer, rolesClaim.Value);
        Assert.False(issued.TryGetClaim("role", out _));
        using var cookie = await CookieGet(factory, sessionJwt);
        Assert.Equal(HttpStatusCode.OK, cookie.StatusCode);
        using var session = await CookieGet(factory, sessionJwt, "/api/v1/session");
        using var doc = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
        Assert.Equal(Roles.Viewer, doc.RootElement.GetProperty("role").GetString());
    }

    [Fact]
    public async Task GetSession_ReportsRoleFromConfiguredClaimType_NotUriClaim()
    {
        await using var factory = LoginFactory();
        var token = TestJwt.Create([Roles.Viewer], roleClaimType: ClaimTypes.Role);
        using var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/session");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var session = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        using var doc = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
        Assert.True(doc.RootElement.GetProperty("authenticated").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("role").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            || string.IsNullOrEmpty(doc.RootElement.GetProperty("role").GetString()));
    }

    public static TheoryData<string, string, string[]> RoleClaimAgreementCases => new()
    {
        { "role", "role", [Roles.Viewer] },
        { "role", "roles", [Roles.Viewer] },
        { "role", ClaimTypes.Role, [Roles.Viewer] },
        { "role", "role", [Roles.QualityEngineer] },
        { "role", "roles", [Roles.QualityEngineer] },
        { "role", ClaimTypes.Role, [Roles.QualityEngineer] },
        { "role", "role", [Roles.Admin] },
        { "role", "roles", [Roles.Admin] },
        { "role", ClaimTypes.Role, [Roles.Admin] },
        { "roles", "roles", [Roles.Viewer] },
        { "roles", "role", [Roles.Viewer] },
        { "roles", ClaimTypes.Role, [Roles.Viewer] },
        { "roles", "roles", [Roles.QualityEngineer] },
        { "roles", "role", [Roles.QualityEngineer] },
        { "roles", ClaimTypes.Role, [Roles.QualityEngineer] },
        { "roles", "roles", [Roles.Admin] },
        { "roles", "role", [Roles.Admin] },
        { "roles", ClaimTypes.Role, [Roles.Admin] },
        { "role", "role", [Roles.Viewer, Roles.QualityEngineer] },
        { "roles", "roles", [Roles.Viewer, Roles.QualityEngineer] },
        { "role", "roles", [Roles.Viewer, Roles.QualityEngineer] },
        { "roles", "role", [Roles.Viewer, Roles.QualityEngineer] },
    };

    [Theory]
    [MemberData(nameof(RoleClaimAgreementCases))]
    public async Task SessionDoesNotGainARoleBearerLacks(string configuredType, string tokenClaimType, string[] roles)
    {
        var store = await StoreWithAlert();
        await using var factory = LoginFactory(store, extra: new Dictionary<string, string> { [ApiAuthentication.RoleClaimTypeKey] = configuredType });
        var token = TestJwt.Create(roles, roleClaimType: tokenClaimType);
        using var bearer = await BearerGet(factory, token);
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(token));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var sessionJwt = SessionCookieValue(CookieLine(login, SessionOptions.SessionCookieName));
        using var cookie = await CookieGet(factory, sessionJwt);
        Assert.Equal(bearer.StatusCode, cookie.StatusCode);
        if (bearer.StatusCode == HttpStatusCode.Forbidden)
        {
            Assert.Equal(HttpStatusCode.Forbidden, cookie.StatusCode);
        }

        if (roles.Contains(Roles.QualityEngineer) || roles.Contains(Roles.Admin))
        {
            using var bearerAck = await BearerAck(factory, store, token);
            using var sessionAck = await CookieAck(factory, store, sessionJwt, await CsrfFromBody(login));
            Assert.Equal(bearerAck.StatusCode, sessionAck.StatusCode);
            if (bearerAck.StatusCode == HttpStatusCode.Forbidden)
            {
                Assert.Equal(HttpStatusCode.Forbidden, sessionAck.StatusCode);
            }
        }
    }

    [Theory]
    [InlineData("role", "role")]
    [InlineData("roles", "roles")]
    public async Task MixedConfiguredAndUriRoleClaims_HonorOnlyConfiguredType(string configuredType, string tokenClaimType)
    {
        var store = await StoreWithAlert();
        await using var factory = LoginFactory(store, extra: new Dictionary<string, string> { [ApiAuthentication.RoleClaimTypeKey] = configuredType });
        var token = TestJwt.Create(
            [Roles.Viewer],
            roleClaimType: tokenClaimType,
            extraClaims: new Dictionary<string, object> { [ClaimTypes.Role] = Roles.Admin });

        using var bearer = await BearerGet(factory, token);
        Assert.Equal(HttpStatusCode.OK, bearer.StatusCode);
        using var bearerAck = await BearerAck(factory, store, token);
        await AssertProblem(bearerAck, HttpStatusCode.Forbidden);

        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(token));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        using var loginBody = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        Assert.Equal(Roles.Viewer, loginBody.RootElement.GetProperty("role").GetString());

        var sessionJwt = SessionCookieValue(CookieLine(login, SessionOptions.SessionCookieName));
        var issued = new JsonWebToken(sessionJwt);
        Assert.True(issued.TryGetClaim(configuredType, out var configuredClaim));
        Assert.Equal(Roles.Viewer, configuredClaim.Value);
        Assert.False(issued.TryGetClaim(ClaimTypes.Role, out var uriClaim) && uriClaim.Value == Roles.Admin);
        Assert.DoesNotContain(
            issued.Claims,
            c => string.Equals(c.Value, Roles.Admin, StringComparison.Ordinal)
                && (c.Type == configuredType || c.Type == ClaimTypes.Role));

        using var cookie = await CookieGet(factory, sessionJwt);
        Assert.Equal(HttpStatusCode.OK, cookie.StatusCode);
        using var session = await CookieGet(factory, sessionJwt, "/api/v1/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        using var doc = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
        Assert.Equal(Roles.Viewer, doc.RootElement.GetProperty("role").GetString());

        using var sessionAck = await CookieAck(factory, store, sessionJwt, await CsrfFromBody(login));
        await AssertProblem(sessionAck, HttpStatusCode.Forbidden);
        Assert.Equal(AlertStates.Open, Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).State);
    }


    [Fact]
    public async Task Cookie_TokenWithoutExp_IsRejected()
    {
        await using var factory = LoginFactory();
        var token = TestJwt.Create([Roles.Viewer], withExpiry: false);
        await AssertProblem(await CookieGet(factory, token), HttpStatusCode.Unauthorized);
        // Bearer already requires exp (RequireExpirationTime); both paths are 401.
        await AssertProblem(await BearerGet(factory, token), HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Cookie_TokenWithoutIat_IsRejected_ButBearerWorks()
    {
        await using var factory = LoginFactory();
        var token = TestJwt.Create([Roles.Viewer], withIssuedAt: false);
        await AssertProblem(await CookieGet(factory, token), HttpStatusCode.Unauthorized);
        using var bearer = await BearerGet(factory, token);
        Assert.Equal(HttpStatusCode.OK, bearer.StatusCode);
    }

    [Fact]
    public async Task Cookie_TokenWithLifetimeLongerThanCap_IsRejected_ButBearerWorks()
    {
        await using var factory = LoginFactory();
        var now = DateTime.UtcNow;
        var token = TestJwt.Create([Roles.Viewer], issuedAt: now.AddMinutes(-1), notBefore: now.AddMinutes(-1), expires: now.AddMinutes(60));
        await AssertProblem(await CookieGet(factory, token), HttpStatusCode.Unauthorized);
        using var bearer = await BearerGet(factory, token);
        Assert.Equal(HttpStatusCode.OK, bearer.StatusCode);
    }

    [Fact]
    public async Task Cookie_TokenWithExpBeyondNowPlusCap_IsRejected_ButBearerWorks()
    {
        await using var factory = LoginFactory();
        var now = DateTime.UtcNow;
        // nbf is in the past so Bearer accepts the token; iat is in the future so exp-iat stays within the cap
        // while exp is later than now + cap + clock skew.
        var token = TestJwt.Create(
            [Roles.Viewer],
            notBefore: now.AddMinutes(-1),
            issuedAt: now.AddMinutes(10),
            expires: now.AddMinutes(20));
        await AssertProblem(await CookieGet(factory, token), HttpStatusCode.Unauthorized);
        using var bearer = await BearerGet(factory, token);
        Assert.Equal(HttpStatusCode.OK, bearer.StatusCode);
    }

    [Fact]
    public async Task Production_CookieAuth_IsIgnoredWhenLoginDisabled()
    {
        await using var factory = Factory(environment: "Production");
        var token = TestJwt.Create([Roles.Viewer], expires: DateTime.UtcNow.AddMinutes(10));
        await AssertProblem(await CookieGet(factory, token), HttpStatusCode.Unauthorized);
        using var session = await CookieGet(factory, token, "/api/v1/session");
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        using var doc = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
        Assert.False(doc.RootElement.GetProperty("authenticated").GetBoolean());
        Assert.True(doc.RootElement.GetProperty("csrfToken").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            || string.IsNullOrEmpty(doc.RootElement.GetProperty("csrfToken").GetString()));
        using var bearer = await BearerGet(factory, token);
        Assert.Equal(HttpStatusCode.OK, bearer.StatusCode);
    }

    [Fact]
    public async Task Login_DoesNotExtendExpiryPastOriginalExp()
    {
        await using var factory = LoginFactory();
        using var client = Client(factory);
        using var login = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.Viewer], expires: DateTime.UtcNow.AddMinutes(5))));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var cookie = CookieLine(login, SessionOptions.SessionCookieName);
        var maxAge = cookie.Split(';').Select(p => p.Trim()).First(p => p.StartsWith("max-age=", StringComparison.OrdinalIgnoreCase));
        var seconds = int.Parse(maxAge["max-age=".Length..], System.Globalization.CultureInfo.InvariantCulture);
        Assert.InRange(seconds, 4 * 60 - 30, 5 * 60 + 30);
    }

    [Fact]
    public async Task GetSession_DoesNotReturnCsrf_WhenBearerHeaderIsPresent()
    {
        await using var factory = LoginFactory();
        using var loginClient = Client(factory);
        var token = TestJwt.Create([Roles.Viewer]);
        using var login = await loginClient.SendAsync(LoginMessage(token));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var sessionValue = SessionCookieValue(CookieLine(login, SessionOptions.SessionCookieName));
        var loginCsrf = await CsrfFromBody(login);

        using var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/session");
        request.Headers.TryAddWithoutValidation("Cookie", $"{SessionOptions.SessionCookieName}={sessionValue}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var session = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        using var body = JsonDocument.Parse(await session.Content.ReadAsStringAsync());
        Assert.True(body.RootElement.GetProperty("authenticated").GetBoolean());
        Assert.True(
            body.RootElement.GetProperty("csrfToken").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            || string.IsNullOrEmpty(body.RootElement.GetProperty("csrfToken").GetString()));
        Assert.False(string.IsNullOrEmpty(loginCsrf));
    }

    [Fact]
    public async Task Production_Login_WithoutOrigin_IsRejected()
    {
        await using var factory = Factory(
            environment: "Production",
            settings: new Dictionary<string, string>
            {
                ["Authentication:Session:AllowSessionLogin"] = "true",
                ["Authentication:Session:AllowedOrigins:0"] = AllowedOrigin,
            });
        using var client = Client(factory);
        using var response = await client.SendAsync(LoginMessage(TestJwt.Create([Roles.Viewer]), origin: null));
        await AssertProblem(response, HttpStatusCode.Forbidden);
        Assert.DoesNotContain(SetCookies(response), c => c.StartsWith(SessionOptions.SessionCookieName + "=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task BasicAuthorization_WithSessionCookie_WithoutCsrf_Returns403()
    {
        var store = await StoreWithAlert();
        await using var factory = LoginFactory(store);
        using var loginClient = Client(factory);
        using var login = await loginClient.SendAsync(LoginMessage(TestJwt.Create([Roles.QualityEngineer])));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var sessionValue = SessionCookieValue(CookieLine(login, SessionOptions.SessionCookieName));
        var id = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Id;

        using var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        using var request = AckMessage(id, csrf: null);
        request.Headers.TryAddWithoutValidation("Cookie", $"{SessionOptions.SessionCookieName}={sessionValue}");
        request.Headers.TryAddWithoutValidation("Authorization", "Basic dXNlcjpwYXNz");
        using var response = await client.SendAsync(request);
        await AssertProblem(response, HttpStatusCode.Forbidden);
        Assert.Equal(AlertStates.Open, Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).State);
    }

    [Fact]
    public void CsrfHmac_MatchesRfc5869Vector_AndUsesDomainSeparationPrefix()
    {
        // Fixed IKM = bytes 0x00..0x1f; vector computed independently (RFC 5869 HKDF-SHA256, salt none, info SFQC-CSRF-v1, L=32).
        var ikm = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        var security = new SessionSecurity(ikm, credentials: null);
        const string jwt = "eyJhbGciOiJIUzI1NiJ9.e30.signature";
        Assert.Equal("SFQC-CSRF-v1", SessionSecurity.CsrfHkdfInfo);
        Assert.Equal("SFQC-CSRF-v1|", SessionSecurity.CsrfMessagePrefix);
        Assert.Equal("rlxae5ijVoplKcZjOrMnAD-szRPWpKyIP66ylpikO1Q", security.TokenFor(jwt));

        var derived = HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, outputLength: 32, salt: null, info: Encoding.UTF8.GetBytes("SFQC-CSRF-v1"));
        Assert.Equal("02fb5d24b0ba234033fec283eb47a6213e381d209a33cdaeea26d6ae860a925c", Convert.ToHexString(derived).ToLowerInvariant());
        Assert.NotEqual(Base64Url(HMACSHA256.HashData(derived, Encoding.UTF8.GetBytes(jwt))), security.TokenFor(jwt));
        Assert.NotEqual(Base64Url(HMACSHA256.HashData(new byte[32], Encoding.UTF8.GetBytes("SFQC-CSRF-v1|" + jwt))), security.TokenFor(jwt));
        Assert.NotEqual(Base64Url(HMACSHA256.HashData(ikm, Encoding.UTF8.GetBytes("SFQC-CSRF-v1|" + jwt))), security.TokenFor(jwt));
    }

    [Fact]
    public void NginxProxy_ClearsForwardedHeaders()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "dashboard", "nginx.conf");
        path = Path.GetFullPath(path);
        Assert.True(File.Exists(path), path);
        var text = File.ReadAllText(path);
        Assert.Contains("proxy_set_header X-Forwarded-For \"\";", text, StringComparison.Ordinal);
        Assert.Contains("proxy_set_header X-Real-IP \"\";", text, StringComparison.Ordinal);
        Assert.Contains("proxy_set_header Forwarded \"\";", text, StringComparison.Ordinal);
        const string csp = "default-src 'self'; img-src 'self' data:; style-src 'self' 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
        Assert.Contains(csp, text, StringComparison.Ordinal);
    }

    [Fact]
    public void ViteDevProxy_ClearsForwardedHeaders()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "dashboard", "vite.config.ts");
        path = Path.GetFullPath(path);
        Assert.True(File.Exists(path), path);
        var text = File.ReadAllText(path);
        Assert.Contains("proxyReq.removeHeader('x-forwarded-for')", text, StringComparison.Ordinal);
        Assert.Contains("proxyReq.removeHeader('x-real-ip')", text, StringComparison.Ordinal);
        Assert.Contains("proxyReq.removeHeader('forwarded')", text, StringComparison.Ordinal);
    }


    private static async Task<HttpResponseMessage> BearerAck(ApiFactory factory, InMemoryQcStore store, string token)
    {
        var id = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Id;
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        var request = AckMessage(id, csrf: null);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> CookieAck(ApiFactory factory, InMemoryQcStore store, string sessionJwt, string csrf)
    {
        var id = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Id;
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        var request = AckMessage(id, csrf);
        request.Headers.TryAddWithoutValidation("Cookie", $"{SessionOptions.SessionCookieName}={sessionJwt}; {SessionOptions.CsrfCookieName}={csrf}");
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> CookieGet(
ApiFactory factory, string token, string path = "/api/v1/devices")
    {
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("Cookie", $"{SessionOptions.SessionCookieName}={token}");
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> BearerGet(ApiFactory factory, string token, string path = "/api/v1/devices")
    {
        var client = factory.CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { HandleCookies = false, AllowAutoRedirect = false });
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await client.SendAsync(request);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class CollectingLogger : ILogger
    {
        public List<string> Messages { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            Messages.Add(formatter(state, exception));
        }
    }

    private sealed class HostEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "test";
        public string ContentRootPath { get; set; } = ".";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
