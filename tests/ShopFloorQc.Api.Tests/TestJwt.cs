using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace ShopFloorQc.Api.Tests;

/// <summary>
/// Test tokens signed with a symmetric key generated at runtime (nothing committed). Shared by the Api and Storage tests.
/// </summary>
public static class TestJwt
{
    public const string Issuer = "shopfloorqc-tests";
    public const string Audience = "shopfloorqc-api";

    // 64 bytes, so HS384/HS512 tokens can be signed with the right key (algorithm-pinning tests).
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(64);

    /// <summary>The test signing key (copy), for independently computing the CSRF HMAC.</summary>
    public static byte[] SigningKey => (byte[])Key.Clone();

    /// <summary>Bearer configuration as configuration keys (":" separators).</summary>
    public static IReadOnlyDictionary<string, string> Settings { get; } = new Dictionary<string, string>
    {
        ["Authentication:Schemes:Bearer:ValidIssuer"] = Issuer,
        ["Authentication:Schemes:Bearer:ValidAudiences:0"] = Audience,
        ["Authentication:Schemes:Bearer:SigningKeys:0:Issuer"] = Issuer,
        ["Authentication:Schemes:Bearer:SigningKeys:0:Value"] = Convert.ToBase64String(Key),
    };

    /// <summary>The same configuration as environment variables ("__" separators), for real-process tests.</summary>
    public static IReadOnlyDictionary<string, string> EnvironmentVariables { get; } =
        Settings.ToDictionary(kv => kv.Key.Replace(":", "__", StringComparison.Ordinal), kv => kv.Value);

    /// <summary>Create a token. Defaults: valid issuer/audience/key, HS256, expires in 10 minutes (no <c>exp</c> when <paramref name="withExpiry"/> is false).</summary>
    public static string Create(
        IEnumerable<string>? roles,
        string issuer = Issuer,
        string audience = Audience,
        DateTime? notBefore = null,
        DateTime? expires = null,
        byte[]? key = null,
        bool sign = true,
        string subject = "test-user",
        string algorithm = SecurityAlgorithms.HmacSha256,
        bool withExpiry = true,
        bool withSubject = true,
        bool withIssuedAt = true,
        DateTime? issuedAt = null,
        IEnumerable<string>? audiences = null,
        IReadOnlyDictionary<string, object>? extraClaims = null,
        string roleClaimType = "role")
    {
        var now = DateTime.UtcNow;
        var claims = new Dictionary<string, object>();
        if (withSubject)
        {
            claims["sub"] = subject;
        }

        var roleList = roles?.ToArray() ?? [];
        if (roleList.Length > 0)
        {
            claims[roleClaimType] = roleList.Length == 1 ? roleList[0] : roleList;
        }

        if (extraClaims is not null)
        {
            foreach (var (name, value) in extraClaims)
            {
                claims[name] = value;
            }
        }

        var audienceList = audiences?.Where(a => a is not null).ToArray() ?? [];
        if (audienceList.Length > 0)
        {
            claims["aud"] = audienceList;
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = string.IsNullOrEmpty(issuer) ? null : issuer,
            Audience = audienceList.Length > 0 ? null : audience,
            Claims = claims,
            NotBefore = notBefore ?? now.AddMinutes(-1),
            IssuedAt = withIssuedAt ? issuedAt ?? notBefore ?? now.AddMinutes(-1) : null,
            Expires = withExpiry ? expires ?? now.AddMinutes(10) : null,
            SigningCredentials = sign ? new SigningCredentials(new SymmetricSecurityKey(key ?? Key), algorithm) : null,
        };
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }

    /// <summary>A different random key (bad signature).</summary>
    public static byte[] OtherKey() => RandomNumberGenerator.GetBytes(32);
}
