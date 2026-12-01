using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ShopFloorQc.Api;

/// <summary>
/// Issues short-lived session JWTs and binds the CSRF token to that JWT (HMAC of the cookie value with an
/// HKDF-derived key, domain-separated from token signatures).
/// </summary>
public sealed class SessionSecurity
{
    /// <summary>HKDF info used to derive the CSRF HMAC key from the signing key.</summary>
    public const string CsrfHkdfInfo = "SFQC-CSRF-v1";

    /// <summary>Prefix of the HMAC message, so a JWT signing input (which starts with "eyJ") cannot collide.</summary>
    public const string CsrfMessagePrefix = "SFQC-CSRF-v1|";

    private readonly byte[]? _csrfKey;
    private readonly SigningCredentials? _credentials;
    private readonly string? _audience;
    private readonly string _roleClaimType;

    /// <summary>Build from the configured bearer signing key (the first symmetric key of at least 32 bytes).</summary>
    public SessionSecurity(byte[]? hmacKey, SigningCredentials? credentials, string? audience = null, string? roleClaimType = null)
    {
        if (hmacKey is { Length: >= ApiAuthentication.MinSymmetricKeyBytes })
        {
            _csrfKey = HKDF.DeriveKey(HashAlgorithmName.SHA256, hmacKey, outputLength: 32, salt: null, info: Encoding.UTF8.GetBytes(CsrfHkdfInfo));
        }

        _credentials = credentials;
        _audience = string.IsNullOrWhiteSpace(audience) ? null : audience;
        _roleClaimType = string.IsNullOrWhiteSpace(roleClaimType) ? TokenIdentity.RoleClaim : roleClaimType;
    }

    /// <summary>The single configured role claim type (default <c>role</c>).</summary>
    public string RoleClaimType => _roleClaimType;

    /// <summary>Whether a local symmetric key is available to issue session tokens and bind CSRF.</summary>
    public bool CanIssue => _credentials is not null && _csrfKey is not null;

    /// <summary>Create from <c>Authentication:Schemes:Bearer</c> (SigningKeys).</summary>
    public static SessionSecurity FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var bearer = configuration.GetSection(ApiAuthentication.BearerSection);
        foreach (var key in bearer.GetSection("SigningKeys").GetChildren())
        {
            var value = key["Value"];
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            var buffer = new byte[value.Length];
            if (!Convert.TryFromBase64String(value, buffer, out var length) || length < ApiAuthentication.MinSymmetricKeyBytes)
            {
                CryptographicOperations.ZeroMemory(buffer);
                continue;
            }

            var bytes = buffer.AsSpan(0, length).ToArray();
            CryptographicOperations.ZeroMemory(buffer);
            var algorithm = ApiAuthentication.SigningAlgorithms(bearer)
                .FirstOrDefault(a => a.StartsWith("HS", StringComparison.Ordinal)) ?? ApiAuthentication.DefaultSymmetricAlgorithm;
            var credentials = new SigningCredentials(new SymmetricSecurityKey(bytes), AlgorithmToJws(algorithm));
            var audience = ApiAuthentication.Values(bearer, "ValidAudience", "ValidAudiences").FirstOrDefault();
            return new SessionSecurity(bytes, credentials, audience, ApiAuthentication.RoleClaimType(configuration));
        }

        return new SessionSecurity(null, null, roleClaimType: ApiAuthentication.RoleClaimType(configuration));
    }

    /// <summary>HMAC-based CSRF token bound to this session JWT. Returns empty when no key is configured.</summary>
    public string TokenFor(string sessionJwt)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionJwt);
        if (_csrfKey is null)
        {
            return string.Empty;
        }

        var data = Encoding.UTF8.GetBytes(CsrfMessagePrefix + sessionJwt);
        var mac = HMACSHA256.HashData(_csrfKey, data);
        CryptographicOperations.ZeroMemory(data);
        return Base64Url(mac);
    }

    /// <summary>
    /// Issue a session JWT with the same identity as <paramref name="validated"/> and an expiry no later than
    /// <see cref="SessionOptions.LifetimeMinutes"/> from now (and no later than the original token's <c>exp</c>).
    /// </summary>
    public (string Token, DateTimeOffset ExpiresAt, string CsrfToken) Issue(
        TokenValidationResult validated,
        SessionOptions options,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(validated);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        if (!CanIssue)
        {
            throw new InvalidOperationException(
                "Token-exchange login needs a local symmetric SigningKey (at least 32 bytes) to issue a session token.");
        }

        var now = clock.GetUtcNow();
        var cap = now.AddMinutes(options.LifetimeMinutes);
        var expiresAt = OriginalExpiry(validated.SecurityToken) is { } original && original < cap ? original : cap;
        if (expiresAt < now)
        {
            expiresAt = now;
        }

        if (!TryGetIdentity(validated, out var subject, out var issuer))
        {
            throw new InvalidOperationException("A session token requires a non-empty issuer and subject.");
        }

        var roles = RolesFrom(validated.ClaimsIdentity);
        var audience = _audience ?? Audiences(validated.SecurityToken).FirstOrDefault() ?? string.Empty;

        var claims = new Dictionary<string, object> { ["sub"] = subject };
        if (roles.Length == 1)
        {
            claims[_roleClaimType] = roles[0];
        }
        else if (roles.Length > 1)
        {
            claims[_roleClaimType] = roles;
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            NotBefore = now.UtcDateTime,
            IssuedAt = now.UtcDateTime,
            Expires = expiresAt.UtcDateTime,
            SigningCredentials = _credentials,
        };
        var token = new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
        return (token, expiresAt, TokenFor(token));
    }

    /// <summary>Fixed-time compare of a candidate CSRF token against the value bound to the session JWT.</summary>
    public bool Matches(string sessionJwt, string candidate)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionJwt);
        if (string.IsNullOrEmpty(candidate) || _csrfKey is null)
        {
            return false;
        }

        var expected = TokenFor(sessionJwt);
        var expectedBytes = Encoding.UTF8.GetBytes(expected);
        var candidateBytes = Encoding.UTF8.GetBytes(candidate);
        return expectedBytes.Length == candidateBytes.Length
            && CryptographicOperations.FixedTimeEquals(expectedBytes, candidateBytes);
    }

    /// <summary>
    /// Subject and issuer from a validated token. False when either is missing, empty or whitespace.
    /// There is no fallback identity (no "anonymous").
    /// </summary>
    public static bool TryGetIdentity(TokenValidationResult validated, out string subject, out string issuer)
    {
        ArgumentNullException.ThrowIfNull(validated);
        subject = "";
        issuer = "";
        return TokenIdentity.TryGet(validated, out subject, out issuer);
    }


    /// <summary>Roles from the configured claim type only (no URI or other fallback).</summary>
    public string[] RolesFrom(ClaimsIdentity? identity)
    {
        if (identity is null)
        {
            return [];
        }

        return identity.FindAll(_roleClaimType)
            .Select(c => c.Value)
            .Where(v => !string.IsNullOrEmpty(v))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>The first role from the configured claim type, or null.</summary>
    public string? RoleFrom(ClaimsIdentity? identity)
    {
        var roles = RolesFrom(identity);
        return roles.Length == 0 ? null : roles[0];
    }

    /// <inheritdoc cref="RoleFrom(ClaimsIdentity?)"/>
    public string? RoleFrom(ClaimsPrincipal? user) => RoleFrom(user?.Identities.FirstOrDefault());

    /// <summary>
    /// Extra rules for a JWT presented as the session cookie (not as a Bearer header). Rejects a missing <c>exp</c>
    /// or <c>iat</c>, a lifetime (<c>exp - iat</c>) longer than <see cref="SessionOptions.LifetimeMinutes"/>, or an
    /// <c>exp</c> later than now plus that cap (plus the same clock skew used for JWT validation,
    /// <see cref="ApiAuthentication.TokenClockSkew"/>). Also requires a non-empty issuer and subject.
    /// </summary>
    public static bool CookieTokenIsAcceptable(
        SecurityToken token,
        ClaimsPrincipal? user,
        SessionOptions options,
        TimeProvider clock,
        TimeSpan clockSkew)
    {
        ArgumentNullException.ThrowIfNull(token);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);
        if (!HasClaim(token, "exp") || !HasClaim(token, "iat"))
        {
            return false;
        }

        var exp = new DateTimeOffset(DateTime.SpecifyKind(token.ValidTo, DateTimeKind.Utc));
        var iat = IssuedAt(token);
        if (iat is null)
        {
            return false;
        }

        var cap = TimeSpan.FromMinutes(options.LifetimeMinutes);
        if (exp - iat.Value > cap)
        {
            return false;
        }

        if (exp > clock.GetUtcNow() + cap + clockSkew)
        {
            return false;
        }

        return TokenIdentity.TryGet(token, user, out _, out _);
    }

    private static bool HasClaim(SecurityToken token, string name) =>
        token is JsonWebToken jwt && jwt.TryGetClaim(name, out var claim) && !string.IsNullOrWhiteSpace(claim.Value);

    private static DateTimeOffset? IssuedAt(SecurityToken token)
    {
        if (token is JsonWebToken jwt && jwt.TryGetClaim("iat", out var claim) && long.TryParse(claim.Value, out var seconds))
        {
            return DateTimeOffset.FromUnixTimeSeconds(seconds);
        }

        return null;
    }

    private static DateTimeOffset? OriginalExpiry(SecurityToken token)
    {
        if (token.ValidTo == DateTime.MinValue)
        {
            return null;
        }

        return new DateTimeOffset(DateTime.SpecifyKind(token.ValidTo, DateTimeKind.Utc));
    }

    private static IEnumerable<string> Audiences(SecurityToken token) =>
        token is JsonWebToken jwt ? jwt.Audiences : [];

    private static string AlgorithmToJws(string algorithm) => algorithm switch
    {
        "HS256" => SecurityAlgorithms.HmacSha256,
        "HS384" => SecurityAlgorithms.HmacSha384,
        "HS512" => SecurityAlgorithms.HmacSha512,
        _ => SecurityAlgorithms.HmacSha256,
    };

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
