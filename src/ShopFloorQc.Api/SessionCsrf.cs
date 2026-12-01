using System.Security.Cryptography;
using System.Text;

namespace ShopFloorQc.Api;

/// <summary>
/// CSRF checks for cookie-authenticated, state-changing requests: a CSRF token bound to the session JWT, plus Origin / Sec-Fetch-Site.
/// Requests that present a Bearer authorization header are exempt (the header is not sent automatically by the browser).
/// </summary>
public static class SessionCsrf
{
    /// <summary>True when the request would authenticate with the session cookie rather than a Bearer header.</summary>
    public static bool UsesSessionCookie(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (HasBearerCredential(request))
        {
            return false;
        }

        return request.Cookies.ContainsKey(SessionOptions.SessionCookieName);
    }

    /// <summary>True when the Authorization header carries a Bearer credential (possibly invalid). The handler will use it and will not fall back to the cookie.</summary>
    public static bool HasBearerCredential(HttpRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var header = request.Headers.Authorization.ToString();
        return header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) && header.Length > "Bearer ".Length && !string.IsNullOrWhiteSpace(header["Bearer ".Length..]);
    }

    /// <summary>GET, HEAD, OPTIONS and TRACE do not change server state.</summary>
    public static bool IsSafeMethod(string method) =>
        HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method);

    /// <summary>
    /// Whether a cookie-authenticated mutation may proceed: the CSRF header matches the CSRF cookie (fixed-time
    /// compare), that value is bound to the session JWT, and the request is same-origin or its Origin is in
    /// <see cref="SessionOptions.AllowedOrigins"/>.
    /// </summary>
    public static bool RequestPasses(HttpRequest request, SessionOptions options, SessionSecurity security)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(security);
        return CsrfTokensMatch(request, security) && OriginIsAllowed(request, options);
    }

    /// <summary>
    /// Double-submit plus binding: <c>X-CSRF-Token</c> equals the <c>sfqc.csrf</c> cookie, and that value is the
    /// HMAC of the session JWT. A matching pair that is not bound to this session is rejected.
    /// </summary>
    public static bool CsrfTokensMatch(HttpRequest request, SessionSecurity security)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(security);
        if (!request.Cookies.TryGetValue(SessionOptions.SessionCookieName, out var session) || string.IsNullOrEmpty(session))
        {
            return false;
        }

        if (!request.Cookies.TryGetValue(SessionOptions.CsrfCookieName, out var cookie) || string.IsNullOrEmpty(cookie))
        {
            return false;
        }

        var header = request.Headers[SessionOptions.CsrfHeaderName].ToString();
        if (string.IsNullOrEmpty(header))
        {
            return false;
        }

        var cookieBytes = Encoding.UTF8.GetBytes(cookie);
        var headerBytes = Encoding.UTF8.GetBytes(header);
        if (cookieBytes.Length != headerBytes.Length || !CryptographicOperations.FixedTimeEquals(cookieBytes, headerBytes))
        {
            return false;
        }

        return security.Matches(session, cookie);
    }

    /// <summary>
    /// <c>Sec-Fetch-Site: same-origin</c> is accepted (the dashboard proxy is same-origin in the browser).
    /// <c>cross-site</c> is rejected. Otherwise the Origin header must be listed in <see cref="SessionOptions.AllowedOrigins"/>.
    /// Missing Origin and a missing or unrecognised Sec-Fetch-Site fail closed.
    /// </summary>
    public static bool OriginIsAllowed(HttpRequest request, SessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (string.Equals(site, "cross-site", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.Equals(site, "same-origin", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var origin = request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(origin))
        {
            return false;
        }

        return options.AllowedOrigins.Exists(allowed => string.Equals(allowed, origin, StringComparison.Ordinal));
    }

    /// <summary>Origin check used by the token-exchange login (no session cookie yet).</summary>
    public static bool LoginOriginIsAllowed(HttpRequest request, SessionOptions options, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        var site = request.Headers["Sec-Fetch-Site"].ToString();
        if (string.Equals(site, "same-origin", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (string.Equals(site, "cross-site", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var origin = request.Headers.Origin.ToString();
        if (string.IsNullOrEmpty(origin))
        {
            // Local curl against the API in Development may omit Origin. Production must send Origin or
            // Sec-Fetch-Site: same-origin.
            return environment.IsDevelopment();
        }

        return options.AllowedOrigins.Exists(allowed => string.Equals(allowed, origin, StringComparison.Ordinal));
    }

    /// <summary>
    /// After authentication: cookie-authenticated mutations must pass <see cref="RequestPasses"/>; otherwise 403.
    /// </summary>
    public static IApplicationBuilder UseSessionCookieCsrf(this IApplicationBuilder app)
    {
        ArgumentNullException.ThrowIfNull(app);
        return app.Use(async (context, next) =>
        {
            if (!IsSafeMethod(context.Request.Method) && UsesSessionCookie(context.Request))
            {
                var options = context.RequestServices.GetRequiredService<Microsoft.Extensions.Options.IOptions<SessionOptions>>().Value;
                var security = context.RequestServices.GetRequiredService<SessionSecurity>();
                if (!RequestPasses(context.Request, options, security))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    var problems = context.RequestServices.GetRequiredService<IProblemDetailsService>();
                    await problems.WriteAsync(new ProblemDetailsContext
                    {
                        HttpContext = context,
                        ProblemDetails =
                        {
                            Status = StatusCodes.Status403Forbidden,
                            Title = "Forbidden",
                            Detail = "The CSRF check failed.",
                        },
                    }).ConfigureAwait(false);
                    return;
                }
            }

            await next().ConfigureAwait(false);
        });
    }
}
