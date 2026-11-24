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

    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);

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

    /// <summary>Create a token. Defaults: valid issuer/audience/key, expires in 10 minutes.</summary>
    public static string Create(
        IEnumerable<string>? roles,
        string issuer = Issuer,
        string audience = Audience,
        DateTime? notBefore = null,
        DateTime? expires = null,
        byte[]? key = null,
        bool sign = true,
        string subject = "test-user")
    {
        var now = DateTime.UtcNow;
        var claims = new Dictionary<string, object> { ["sub"] = subject };
        var roleList = roles?.ToArray() ?? [];
        if (roleList.Length > 0)
        {
            claims["role"] = roleList;
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            Claims = claims,
            NotBefore = notBefore ?? now.AddMinutes(-1),
            IssuedAt = notBefore ?? now.AddMinutes(-1),
            Expires = expires ?? now.AddMinutes(10),
            SigningCredentials = sign ? new SigningCredentials(new SymmetricSecurityKey(key ?? Key), SecurityAlgorithms.HmacSha256) : null,
        };
        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }

    /// <summary>A different random key (bad signature).</summary>
    public static byte[] OtherKey() => RandomNumberGenerator.GetBytes(32);
}
