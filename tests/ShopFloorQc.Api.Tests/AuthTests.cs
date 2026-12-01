using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using ShopFloorQc.Storage;
using static ShopFloorQc.Api.ApiAuthentication;

namespace ShopFloorQc.Api.Tests;

/// <summary>JWT bearer authentication and role policies (#20), in Production unless stated otherwise.</summary>
public class AuthTests
{
    private const string DevicesUrl = "/api/v1/devices";

    private static ApiFactory Anonymous(string environment = "Production", IReadOnlyDictionary<string, string>? settings = null) =>
        new(new InMemoryQcStore(), environment, settings, clientRole: null);

    private static async Task<HttpResponseMessage> GetWithToken(ApiFactory factory, string url, string? token)
    {
        using var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return await client.SendAsync(request);
    }

    private static async Task AssertProblem(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal((int)status, doc.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task NoToken_Returns401ProblemDetails_WithBareBearerChallenge()
    {
        await using var factory = Anonymous();

        using var response = await GetWithToken(factory, DevicesUrl, null);

        await AssertProblem(response, HttpStatusCode.Unauthorized);
        Assert.Equal("Bearer", response.Headers.WwwAuthenticate.Single().ToString());
    }

    public static TheoryData<string, Func<string>> InvalidTokens => new()
    {
        { "expired", () => TestJwt.Create([Roles.Viewer], notBefore: DateTime.UtcNow.AddHours(-2), expires: DateTime.UtcNow.AddHours(-1)) },
        { "not yet valid", () => TestJwt.Create([Roles.Viewer], notBefore: DateTime.UtcNow.AddHours(1), expires: DateTime.UtcNow.AddHours(2)) },
        { "wrong issuer", () => TestJwt.Create([Roles.Viewer], issuer: "https://evil.example") },
        { "wrong audience", () => TestJwt.Create([Roles.Viewer], audience: "other-api") },
        { "bad signature", () => TestJwt.Create([Roles.Viewer], key: TestJwt.OtherKey()) },
        { "unsigned (alg none)", () => TestJwt.Create([Roles.Viewer], sign: false) },
        { "no exp claim", () => TestJwt.Create([Roles.Viewer], withExpiry: false) },
        { "right key, other algorithm (HS384)", () => TestJwt.Create([Roles.Viewer], algorithm: SecurityAlgorithms.HmacSha384) },
        { "right key, other algorithm (HS512)", () => TestJwt.Create([Roles.Viewer], algorithm: SecurityAlgorithms.HmacSha512) },
        { "not a JWT", () => "not-a-token" },
        { "no sub claim", () => TestJwt.Create([Roles.Viewer], withSubject: false) },
        { "nameid only (no sub)", () => TestJwt.Create([Roles.Viewer], withSubject: false, extraClaims: new Dictionary<string, object> { ["nameid"] = "evil" }) },
    };

    [Theory]
    [MemberData(nameof(InvalidTokens))]
    public async Task InvalidToken_Returns401ProblemDetails_WithoutValidationDetails(string kind, Func<string> token)
    {
        await using var factory = Anonymous();

        using var response = await GetWithToken(factory, DevicesUrl, token());

        await AssertProblem(response, HttpStatusCode.Unauthorized);
        var challenge = string.Join(",", response.Headers.WwwAuthenticate.Select(h => h.ToString()));
        Assert.DoesNotContain("error_description", challenge, StringComparison.Ordinal);
        Assert.DoesNotContain("IDX", await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(kind));
    }

    [Theory]
    [InlineData("Guest")]
    [InlineData("viewer")] // role names are case-sensitive
    [InlineData(null)]
    public async Task ValidTokenWithoutReadRole_Returns403ProblemDetails(string? role)
    {
        await using var factory = Anonymous();

        using var response = await GetWithToken(factory, DevicesUrl, TestJwt.Create(role is null ? null : [role]));

        await AssertProblem(response, HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(Roles.Viewer)]
    [InlineData(Roles.QualityEngineer)]
    [InlineData(Roles.Admin)]
    public async Task ReadRoles_CanReadEveryQcEndpoint(string role)
    {
        await using var factory = Anonymous();
        var token = TestJwt.Create([role]);

        foreach (var url in new[] { DevicesUrl, "/api/v1/devices/press-01/characteristics", "/api/v1/violations", "/api/v1/alerts" })
        {
            using var response = await GetWithToken(factory, url, token);
            Assert.True(response.StatusCode is HttpStatusCode.OK or HttpStatusCode.NotFound, $"{url}: {response.StatusCode}");
        }
    }

    [Theory]
    [InlineData("/health")]
    [InlineData("/health/live")]
    public async Task HealthEndpoints_AreAnonymous_AndStatusOnly(string url)
    {
        await using var factory = Anonymous();

        using var response = await GetWithToken(factory, url, null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Healthy", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task FallbackPolicy_ProtectsEndpointsWithoutExplicitPolicy()
    {
        // The OpenAPI document has no policy of its own; outside Development the fallback policy requires a token.
        await using var factory = Anonymous(settings: new Dictionary<string, string> { ["Api:ExposeOpenApi"] = "true" });

        using var anonymous = await GetWithToken(factory, "/openapi/v1.json", null);
        using var authenticated = await GetWithToken(factory, "/openapi/v1.json", TestJwt.Create([Roles.Viewer]));

        await AssertProblem(anonymous, HttpStatusCode.Unauthorized);
        Assert.Equal(HttpStatusCode.OK, authenticated.StatusCode);
    }

    [Fact]
    public async Task OpenApi_InDevelopment_IsAnonymous_AndDeclaresBearerScheme()
    {
        await using var factory = Anonymous("Development");

        using var response = await GetWithToken(factory, "/openapi/v1.json", null);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var scheme = doc.RootElement.GetProperty("components").GetProperty("securitySchemes").GetProperty("Bearer");
        Assert.Equal("http", scheme.GetProperty("type").GetString());
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());
        Assert.Equal("JWT", scheme.GetProperty("bearerFormat").GetString());
        Assert.True(doc.RootElement.GetProperty("security")[0].TryGetProperty("Bearer", out _));
    }

    [Fact]
    public async Task Development_WithoutAuthConfig_Starts_ButProtectedEndpointsReturn401()
    {
        await using var factory = new ApiFactory(new InMemoryQcStore(), "Development", clientRole: null, configureAuth: false);

        using var live = await GetWithToken(factory, "/health/live", null);
        using var devices = await GetWithToken(factory, DevicesUrl, TestJwt.Create([Roles.Viewer]));

        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, devices.StatusCode);
    }

    public static TheoryData<string, Dictionary<string, string>> IncompleteConfigurations => new()
    {
        { "nothing", new Dictionary<string, string>() },
        { "no audience", Without(TestJwt.Settings, "ValidAudiences:0") },
        { "no issuer", Without(TestJwt.Settings, "ValidIssuer") },
        { "no key", Without(TestJwt.Settings, "SigningKeys:0:Value") },
        { "key issuer mismatch", With(TestJwt.Settings, "SigningKeys:0:Issuer", "someone-else") },
        { "short key", With(TestJwt.Settings, "SigningKeys:0:Value", Convert.ToBase64String(new byte[16])) },
        { "key not base64", With(TestJwt.Settings, "SigningKeys:0:Value", "%%%") },
        { "http authority", With(Without(TestJwt.Settings, "SigningKeys:0:Value"), "Authority", "http://idp.example") },
        { "algorithm none", With(TestJwt.Settings, "ValidAlgorithms:0", "none") },
        { "unknown algorithm", With(TestJwt.Settings, "ValidAlgorithms:0", "HS1") },
    };

    private static Dictionary<string, string> Without(IReadOnlyDictionary<string, string> s, string suffix) =>
        s.Where(kv => !kv.Key.EndsWith(suffix, StringComparison.Ordinal)).ToDictionary();

    private static Dictionary<string, string> With(IReadOnlyDictionary<string, string> s, string suffix, string value)
    {
        var d = s.ToDictionary();
        d[$"{BearerSection}:{suffix}"] = value;
        return d;
    }

    [Theory]
    [MemberData(nameof(IncompleteConfigurations))]
    public void Production_IncompleteAuthConfig_RefusesToStart(string kind, Dictionary<string, string> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings.Select(kv => new KeyValuePair<string, string?>(kv.Key, kv.Value))).Build();

        var ex = Assert.Throws<InvalidOperationException>(() => EnsureConfigured(configuration, new FakeEnvironment("Production")));

        Assert.Contains("Refusing to start: authentication is not configured", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TestJwt.Settings[$"{BearerSection}:SigningKeys:0:Value"], ex.Message, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(kind));
    }

    [Fact]
    public async Task Production_HostWithoutAuthConfig_FailsToStart()
    {
        await using var factory = new ApiFactory(new InMemoryQcStore(), "Production", clientRole: null, configureAuth: false);

        var ex = Assert.ThrowsAny<Exception>(() => factory.CreateClient());

        Assert.Contains("authentication is not configured", (ex.InnerException ?? ex).Message + ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CompleteConfigs_AreAccepted()
    {
        Assert.Empty(FindProblems(Section(TestJwt.Settings)));
        Assert.Empty(FindProblems(Section(With(Without(TestJwt.Settings, "SigningKeys:0:Value"), "Authority", "https://idp.example/realms/plant"))));
    }

    [Fact]
    public void SigningAlgorithms_ArePinned_ToHs256WithKeys_Rs256WithAuthority_OrTheConfiguredList()
    {
        Assert.Equal(["HS256"], SigningAlgorithms(Section(TestJwt.Settings)));
        Assert.Equal(["RS256"], SigningAlgorithms(Section(With(Without(TestJwt.Settings, "SigningKeys:0:Value"), "Authority", "https://idp.example/realms/plant"))));
        Assert.Equal(["HS512"], SigningAlgorithms(Section(With(TestJwt.Settings, "ValidAlgorithms:0", "HS512"))));
    }

    [Fact]
    public async Task ConfiguredValidAlgorithms_AreTheOnlyOnesAccepted()
    {
        await using var factory = Anonymous(settings: new Dictionary<string, string> { [$"{BearerSection}:ValidAlgorithms:0"] = SecurityAlgorithms.HmacSha512 });

        using var hs512 = await GetWithToken(factory, DevicesUrl, TestJwt.Create([Roles.Viewer], algorithm: SecurityAlgorithms.HmacSha512));
        using var hs256 = await GetWithToken(factory, DevicesUrl, TestJwt.Create([Roles.Viewer]));

        Assert.Equal(HttpStatusCode.OK, hs512.StatusCode);
        await AssertProblem(hs256, HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task ReservedPolicies_AreRegistered_WithHierarchicalRoles()
    {
        await using var factory = Anonymous();
        using var client = factory.CreateClient();
        var provider = factory.Services.GetRequiredService<IAuthorizationPolicyProvider>();

        static string[] RolesOf(AuthorizationPolicy? p) =>
            p!.Requirements.OfType<Microsoft.AspNetCore.Authorization.Infrastructure.RolesAuthorizationRequirement>().Single().AllowedRoles.Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(new[] { Roles.Admin, Roles.QualityEngineer, Roles.Viewer }, RolesOf(await provider.GetPolicyAsync(Policies.Viewer)));
        Assert.Equal(new[] { Roles.Admin, Roles.QualityEngineer }, RolesOf(await provider.GetPolicyAsync(Policies.QualityEngineer)));
        Assert.Equal(new[] { Roles.Admin }, RolesOf(await provider.GetPolicyAsync(Policies.Admin)));
        Assert.NotNull(await provider.GetFallbackPolicyAsync());
    }

    [Fact]
    public void CommittedAppSettings_ContainNoSigningKeysOrAuthority()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShopFloorQc.sln")))
        {
            dir = dir.Parent;
        }

        var files = Directory.EnumerateFiles(Path.Combine(dir!.FullName, "src", "ShopFloorQc.Api"), "appsettings*.json").ToList();
        Assert.NotEmpty(files);
        foreach (var text in files.Select(File.ReadAllText))
        {
            Assert.DoesNotContain("SigningKeys", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Authority", text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static IConfiguration Section(IReadOnlyDictionary<string, string> settings) =>
        new ConfigurationBuilder().AddInMemoryCollection(settings.Select(kv => new KeyValuePair<string, string?>(kv.Key, kv.Value))).Build().GetSection(BearerSection);

    private sealed class FakeEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "ShopFloorQc.Api";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
