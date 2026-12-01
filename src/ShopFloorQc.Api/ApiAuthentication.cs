using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.OpenApi;

namespace ShopFloorQc.Api;

/// <summary>
/// JWT bearer authentication and role policies (#20). Tokens are validated with the framework's JwtBearer handler,
/// configured from <c>Authentication:Schemes:Bearer</c> (env, user-secrets or <c>dotnet user-jwts</c>; nothing committed).
/// Every endpoint requires an authenticated user unless it opts out; the QC read endpoints require <see cref="Policies.Viewer"/>.
/// </summary>
public static class ApiAuthentication
{
    /// <summary>Configuration section read by the JwtBearer handler.</summary>
    public const string BearerSection = "Authentication:Schemes:Bearer";

    /// <summary>Configuration key for the single JWT claim type that carries roles (default <c>role</c>).</summary>
    public const string RoleClaimTypeKey = "Authentication:RoleClaimType";

    /// <summary>Clock skew applied to JWT lifetime validation, and to the session-cookie expiry cap.</summary>
    public static readonly TimeSpan TokenClockSkew = TimeSpan.FromSeconds(30);

    /// <summary>HttpContext.Items key set when the credential was taken from the session cookie.</summary>
    public const string SessionCookieItemKey = "ShopFloorQc.SessionCookie";

    /// <summary>Default algorithm with <c>SigningKeys</c> (symmetric; what <c>dotnet user-jwts</c> and <c>tools/dev-token.sh</c> sign with).</summary>
    public const string DefaultSymmetricAlgorithm = "HS256";

    /// <summary>Default algorithm with an <c>Authority</c> (asymmetric keys from the provider's metadata).</summary>
    public const string DefaultAuthorityAlgorithm = "RS256";

    /// <summary>Algorithms that may be listed in <c>ValidAlgorithms</c>.</summary>
    public static IReadOnlySet<string> SupportedAlgorithms { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "HS256", "HS384", "HS512", "RS256", "RS384", "RS512", "PS256", "PS384", "PS512", "ES256", "ES384", "ES512",
    };

    /// <summary>
    /// Accepted token signing algorithms: <c>ValidAlgorithms</c> when configured, else HS256 with signing keys or RS256
    /// with an authority.
    /// </summary>
    public static IReadOnlyList<string> SigningAlgorithms(IConfiguration bearer)
    {
        ArgumentNullException.ThrowIfNull(bearer);
        var configured = bearer.GetSection("ValidAlgorithms").GetChildren().Select(c => c.Value).Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!.Trim()).ToList();
        if (configured.Count > 0)
        {
            return configured;
        }

        return [string.IsNullOrWhiteSpace(bearer["Authority"]) ? DefaultSymmetricAlgorithm : DefaultAuthorityAlgorithm];
    }

    /// <summary>Minimum length of a symmetric signing key (HS256 needs at least 256 bits).</summary>
    public const int MinSymmetricKeyBytes = 32;

    /// <summary>Role names carried in the token's <c>role</c> claim.</summary>
    public static class Roles
    {
        /// <summary>Read access to QC data.</summary>
        public const string Viewer = "Viewer";

        /// <summary>Acknowledges alerts; later write operations (re-baseline) will also use this role.</summary>
        public const string QualityEngineer = "QualityEngineer";

        /// <summary>Reserved for administration.</summary>
        public const string Admin = "Admin";
    }

    /// <summary>Authorization policy names. Higher roles include the lower ones.</summary>
    public static class Policies
    {
        /// <summary>Reads: Viewer, QualityEngineer or Admin.</summary>
        public const string Viewer = "Viewer";

        /// <summary>Acknowledging alerts: QualityEngineer or Admin.</summary>
        public const string QualityEngineer = "QualityEngineer";

        /// <summary>Reserved (no endpoint uses it yet): Admin.</summary>
        public const string Admin = "Admin";
    }

    /// <summary>Register authentication, authorization policies and the OpenAPI security scheme.</summary>
    public static IServiceCollection AddShopFloorAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme).PostConfigure<IConfiguration>((o, configuration) =>
        {
            // Only the configured signing algorithm(s) are accepted (no algorithm substitution).
            o.TokenValidationParameters.ValidAlgorithms = SigningAlgorithms(configuration.GetSection(BearerSection));
            o.IncludeErrorDetails = false; // no token validation details in WWW-Authenticate
            o.TokenValidationParameters.ClockSkew = TokenClockSkew;
            o.TokenValidationParameters.RequireExpirationTime = true;
            o.TokenValidationParameters.RequireSignedTokens = true;
            o.TokenValidationParameters.ValidateIssuer = true;
            o.TokenValidationParameters.ValidateAudience = true;
            o.TokenValidationParameters.ValidateLifetime = true;
            o.TokenValidationParameters.ValidateIssuerSigningKey = true;
            // Identity is the JWT sub and iss claims only; do not map them to long SOAP names.
            o.MapInboundClaims = false;
            o.TokenValidationParameters.NameClaimType = TokenIdentity.SubjectClaim;
            o.TokenValidationParameters.RoleClaimType = RoleClaimType(configuration);
            foreach (var handler in o.TokenHandlers)
            {
                if (handler is JsonWebTokenHandler jwtHandler)
                {
                    jwtHandler.MapInboundClaims = false;
                }
            }

            o.Events ??= new JwtBearerEvents();
            var previous = o.Events.OnMessageReceived;
            o.Events.OnMessageReceived = async context =>
            {
                if (previous is not null)
                {
                    await previous(context).ConfigureAwait(false);
                }

                // Prefer a Bearer header: the handler reads it when Token is left unset. Do not fall back to the
                // session cookie on the same request (a dummy header must not skip CSRF by then using the cookie).
                if (!string.IsNullOrEmpty(context.Token) || SessionCsrf.HasBearerCredential(context.Request))
                {
                    return;
                }

                // Cookie authentication is tied to token-exchange login: when it is off, a cookie is ignored
                // (fail closed; protected endpoints return 401).
                var session = context.HttpContext.RequestServices
                    .GetRequiredService<Microsoft.Extensions.Options.IOptions<SessionOptions>>().Value;
                if (!SessionOptions.SessionLoginEnabled(session))
                {
                    return;
                }

                if (context.Request.Cookies.TryGetValue(SessionOptions.SessionCookieName, out var cookie)
                    && !string.IsNullOrEmpty(cookie))
                {
                    context.Token = cookie;
                    context.HttpContext.Items[SessionCookieItemKey] = true;
                }
            };
            var previousValidated = o.Events.OnTokenValidated;
            o.Events.OnTokenValidated = async context =>
            {
                if (previousValidated is not null)
                {
                    await previousValidated(context).ConfigureAwait(false);
                }

                if (!TokenIdentity.TryGet(context.SecurityToken, context.Principal, out _, out _))
                {
                    context.Fail("The access token has no issuer and subject.");
                    return;
                }

                if (!context.HttpContext.Items.ContainsKey(SessionCookieItemKey) || context.SecurityToken is null)
                {
                    return;
                }

                var session = context.HttpContext.RequestServices
                    .GetRequiredService<Microsoft.Extensions.Options.IOptions<SessionOptions>>().Value;
                var clock = context.HttpContext.RequestServices.GetRequiredService<TimeProvider>();
                if (!SessionSecurity.CookieTokenIsAcceptable(context.SecurityToken, context.Principal, session, clock, TokenClockSkew))
                {
                    context.Fail("The session cookie is not acceptable.");
                }
            };
        });

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(Policies.Viewer, p => p.RequireAuthenticatedUser().RequireRole(Roles.Viewer, Roles.QualityEngineer, Roles.Admin))
            .AddPolicy(Policies.QualityEngineer, p => p.RequireAuthenticatedUser().RequireRole(Roles.QualityEngineer, Roles.Admin))
            .AddPolicy(Policies.Admin, p => p.RequireAuthenticatedUser().RequireRole(Roles.Admin));
        return services;
    }

    /// <summary>OpenAPI document transformer: HTTP bearer (JWT) security scheme, required by default.</summary>
    public static Task AddBearerSecurityScheme(OpenApiDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
        document.Components.SecuritySchemes["Bearer"] = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "JWT",
            Description = "JWT bearer token with a role claim (Viewer, QualityEngineer or Admin). /health and /health/live are anonymous.",
        };
        document.Security ??= [];
        document.Security.Add(new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference("Bearer", document)] = [] });
        return Task.CompletedTask;
    }

    /// <summary>
    /// Fail closed: outside Development the API refuses to start unless token validation is fully configured
    /// (issuer(s), audience(s), and either an HTTPS authority or a signing key of at least 256 bits per issuer).
    /// In Development an unconfigured API starts, but every protected endpoint returns 401.
    /// </summary>
    public static void EnsureConfigured(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        EnsureRoleClaimType(configuration);
        if (environment.IsDevelopment())
        {
            return;
        }

        var problems = FindProblems(configuration.GetSection(BearerSection));
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                $"Refusing to start: authentication is not configured ({string.Join("; ", problems)}). Set {BearerSection} " +
                "(ValidIssuer, ValidAudiences, SigningKeys or Authority) from environment variables or user-secrets.");
        }
    }


    /// <summary>
    /// The single JWT claim type used for RBAC on Bearer, cookie and session login.
    /// Unset or omitted, this is <see cref="TokenIdentity.RoleClaim"/> (<c>role</c>).
    /// </summary>
    public static string RoleClaimType(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var raw = configuration[RoleClaimTypeKey];
        if (raw is null)
        {
            return TokenIdentity.RoleClaim;
        }

        return raw.Trim();
    }

    /// <summary>
    /// Claim names that must not be used as <see cref="RoleClaimTypeKey"/>; the configured type has to be a
    /// dedicated role claim. Compared after trimming, case-insensitively. Includes registered JWT names,
    /// common identity and scope names, and the corresponding <see cref="ClaimTypes"/> URIs
    /// (a URI is also rejected by <see cref="IsSimpleClaimName"/>).
    /// </summary>
    public static readonly IReadOnlyList<string> ReservedRoleClaimTypes =
    [
        "sub", "iss", "aud", "exp", "nbf", "iat", "jti",
        "name", "nameid", "unique_name", "email", "scope", "scp",
        ClaimTypes.Name,
        ClaimTypes.NameIdentifier,
        ClaimTypes.Email,
        "http://schemas.microsoft.com/identity/claims/scope",
    ];

    /// <summary>
    /// A simple claim name: a letter, then up to 63 letters, digits, underscores or hyphens (not a URI).
    /// </summary>
    public static bool IsSimpleClaimName(string? value) =>
        !string.IsNullOrEmpty(value) && System.Text.RegularExpressions.Regex.IsMatch(value, @"^[A-Za-z][A-Za-z0-9_-]{0,63}\z");

    /// <summary>Whether <paramref name="value"/> is a reserved JWT registered claim name (case-insensitive).</summary>
    public static bool IsReservedRoleClaimType(string? value) =>
        !string.IsNullOrEmpty(value) && ReservedRoleClaimTypes.Contains(value, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Refuse to start when <see cref="RoleClaimTypeKey"/> is empty, not a simple claim name, or not a dedicated
    /// role claim (a reserved identity, protocol or registered JWT name, including the <see cref="ClaimTypes"/>
    /// URIs in <see cref="ReservedRoleClaimTypes"/>). The configured value is trimmed before it is used and
    /// before it is validated.
    /// </summary>
    public static void EnsureRoleClaimType(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var raw = configuration[RoleClaimTypeKey];
        var value = RoleClaimType(configuration);
        if (raw is not null && !IsSimpleClaimName(value))
        {
            throw new InvalidOperationException(
                $"Refusing to start: {RoleClaimTypeKey} must be a non-empty simple claim name " +
                "(a letter, then letters, digits, '_' or '-', not a URI), not '" + raw + "'.");
        }

        if (!IsSimpleClaimName(value))
        {
            throw new InvalidOperationException(
                $"Refusing to start: {RoleClaimTypeKey} must be a non-empty simple claim name, not '{value}'.");
        }

        if (IsReservedRoleClaimType(value))
        {
            throw new InvalidOperationException(
                $"Refusing to start: {RoleClaimTypeKey} must be a dedicated role claim, not a reserved " +
                "identity, protocol or registered JWT claim name, not '" + (raw ?? value) + "'.");
        }
    }

    /// <summary>Configuration problems of the bearer section (empty when complete).</summary>
    public static IReadOnlyList<string> FindProblems(IConfiguration bearer)
    {
        ArgumentNullException.ThrowIfNull(bearer);
        var problems = new List<string>();
        var issuers = Values(bearer, "ValidIssuer", "ValidIssuers");
        var audiences = Values(bearer, "ValidAudience", "ValidAudiences");
        var authority = bearer["Authority"];
        var keys = bearer.GetSection("SigningKeys").GetChildren().Where(k => !string.IsNullOrWhiteSpace(k["Value"])).ToList();

        if (audiences.Count == 0)
        {
            problems.Add("no ValidAudience(s)");
        }

        foreach (var algorithm in SigningAlgorithms(bearer).Where(a => !SupportedAlgorithms.Contains(a)))
        {
            problems.Add($"ValidAlgorithms contains unsupported '{algorithm}'");
        }

        if (!string.IsNullOrWhiteSpace(authority))
        {
            if (!Uri.TryCreate(authority, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            {
                problems.Add("Authority must be an absolute https URL");
            }

            return problems;
        }

        if (issuers.Count == 0)
        {
            problems.Add("no ValidIssuer(s)");
        }

        if (keys.Count == 0)
        {
            problems.Add("no SigningKeys and no Authority");
        }

        foreach (var key in keys)
        {
            if (!issuers.Contains(key["Issuer"] ?? string.Empty, StringComparer.Ordinal))
            {
                problems.Add($"signing key '{key.Key}' has no Issuer matching ValidIssuer(s)");
            }

            if (!TryKeyLength(key["Value"]!, out var length) || length < MinSymmetricKeyBytes)
            {
                problems.Add($"signing key '{key.Key}' must be base64 of at least {MinSymmetricKeyBytes} bytes");
            }
        }

        return problems;
    }

    internal static List<string> Values(IConfiguration section, string single, string list)
    {
        var values = section.GetSection(list).GetChildren().Select(c => c.Value).ToList();
        values.Add(section[single]);
        return values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v!).ToList();
    }

    private static bool TryKeyLength(string base64, out int length)
    {
        var buffer = new byte[base64.Length];
        var ok = Convert.TryFromBase64String(base64, buffer, out length);
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(buffer);
        return ok;
    }
}
