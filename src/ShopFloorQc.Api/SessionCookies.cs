using System.Security.Cryptography;

namespace ShopFloorQc.Api;

/// <summary>Issue and clear the session (HttpOnly JWT) and CSRF (double-submit) cookies.</summary>
public static class SessionCookies
{
    /// <summary>Build the session cookie (JWT). HttpOnly is always true.</summary>
    public static CookieOptions SessionCookie(SessionOptions options, IHostEnvironment environment, DateTimeOffset expiresAt, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var cookie = BaseCookie(options, environment, expiresAt, clock);
        cookie.HttpOnly = true;
        return cookie;
    }

    /// <summary>Build the CSRF cookie. HttpOnly is always false so a same-origin script can read it; it is not the JWT.</summary>
    public static CookieOptions CsrfCookie(SessionOptions options, IHostEnvironment environment, DateTimeOffset expiresAt, TimeProvider? clock = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var cookie = BaseCookie(options, environment, expiresAt, clock);
        cookie.HttpOnly = false;
        return cookie;
    }

    /// <summary>Clearing options: same path, Secure, SameSite and HttpOnly as the cookie being deleted.</summary>
    public static CookieOptions Clear(SessionOptions options, IHostEnvironment environment, bool httpOnly)
    {
        ArgumentNullException.ThrowIfNull(options);
        var cookie = BaseCookie(options, environment, DateTimeOffset.UnixEpoch, TimeProvider.System);
        cookie.HttpOnly = httpOnly;
        cookie.MaxAge = TimeSpan.Zero;
        cookie.Expires = DateTimeOffset.UnixEpoch;
        return cookie;
    }

    /// <summary>A 32-byte CSRF token, base64url-encoded.</summary>
    public static string NewCsrfToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    private static CookieOptions BaseCookie(SessionOptions options, IHostEnvironment environment, DateTimeOffset expiresAt, TimeProvider? clock)
    {
        var now = (clock ?? TimeProvider.System).GetUtcNow();
        var lifetime = expiresAt - now;
        if (lifetime < TimeSpan.Zero)
        {
            lifetime = TimeSpan.Zero;
        }

        return new CookieOptions
        {
            Path = SessionOptions.CookiePath,
            Secure = SessionOptions.EffectiveCookieSecure(options, environment),
            SameSite = options.CookieSameSite,
            Expires = expiresAt,
            MaxAge = lifetime,
            IsEssential = true,
            // Host-only: do not set Domain (cookie scope is this host).
        };
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
