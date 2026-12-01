using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using JwtRegisteredClaimNames = Microsoft.IdentityModel.JsonWebTokens.JwtRegisteredClaimNames;

namespace ShopFloorQc.Api;

/// <summary>
/// Issues short-lived session JWTs and binds the CSRF token to that JWT (HMAC of the cookie value with the
/// signing key, domain-separated from token signatures).
/// </summary>
public sealed class SessionSecurity
{
    private const string CsrfInfo = "SFQC-CSRF-v1|";

    private readonly byte[]? _csrfKey;
    private readonly SigningCredentials? _credentials;

    /// <summary>Build from the configured bearer signing key (the first symmetric key of at least 32 bytes).</summary>
    public SessionSecurity(byte[]? hmacKey, SigningCredentials? credentials)
    {
        _csrfKey = hmacKey is { Length: >= ApiAuthentication.MinSymmetricKeyBytes } ? hmacKey : null;
        _credentials = credentials;
    }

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
            return new SessionSecurity(bytes, credentials);
        }

        return new SessionSecurity(null, null);
    }

    /// <summary>HMAC-based CSRF token bound to this session JWT. Returns empty when no key is configured.</summary>
    public string TokenFor(string sessionJwt)
    {
        ArgumentException.ThrowIfNullOrEmpty(sessionJwt);
        if (_csrfKey is null)
        {
            return string.Empty;
        }

        var data = Encoding.UTF8.GetBytes(CsrfInfo + sessionJwt);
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

        var identity = validated.ClaimsIdentity;
        var subject = identity?.FindFirst("sub")?.Value
            ?? identity?.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? identity?.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
            ?? "anonymous";
        var roles = (identity?.FindAll(ClaimTypes.Role) ?? []).Concat(identity?.FindAll("role") ?? [])
            .Select(c => c.Value)
            .Where(v => !string.IsNullOrEmpty(v))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var issuer = validated.SecurityToken.Issuer;
        var audience = Audiences(validated.SecurityToken).FirstOrDefault() ?? string.Empty;

        var claims = new Dictionary<string, object> { ["sub"] = subject };
        if (roles.Length == 1)
        {
            claims["role"] = roles[0];
        }
        else if (roles.Length > 1)
        {
            claims["role"] = roles;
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
