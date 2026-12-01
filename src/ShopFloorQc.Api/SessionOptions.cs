using Microsoft.AspNetCore.Http;

namespace ShopFloorQc.Api;

/// <summary>
/// Dashboard same-origin session cookies (#20). Section <c>Authentication:Session</c>.
/// A Development (or explicitly configured) token-exchange login sets an HttpOnly session cookie; OIDC remains a
/// follow-up. Defaults are fail-closed: token login is off unless enabled, and the cookie is Secure outside Development.
/// </summary>
public sealed class SessionOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Authentication:Session";

    /// <summary>HttpOnly cookie that carries the validated JWT. Path is <see cref="CookiePath"/>.</summary>
    public const string SessionCookieName = "sfqc.session";

    /// <summary>Non-HttpOnly double-submit CSRF cookie (not the JWT). Path is <see cref="CookiePath"/>.</summary>
    public const string CsrfCookieName = "sfqc.csrf";

    /// <summary>Header that must match <see cref="CsrfCookieName"/> on cookie-authenticated mutations.</summary>
    public const string CsrfHeaderName = "X-CSRF-Token";

    /// <summary>Cookie path: sent only to the API (and the dashboard's same-origin <c>/api/</c> proxy).</summary>
    public const string CookiePath = "/api";

    /// <summary>
    /// When true, <c>POST /api/v1/session</c> accepts a JWT in the body and sets the session cookie.
    /// Default is <c>false</c>. Enable it in Development (see <c>appsettings.Development.json</c>) or, for a local
    /// compose demo without an identity provider, set it explicitly. Production stays disabled unless configured.
    /// A future OIDC login replaces this exchange; do not treat this as a production identity provider.
    /// </summary>
    public bool AllowSessionLogin { get; set; }

    /// <summary>
    /// Secure flag for the session and CSRF cookies. When unset, cookies are Secure outside Development and not
    /// Secure in Development (HTTP). Compose on HTTP must set this to <c>false</c>.
    /// </summary>
    public bool? CookieSecure { get; set; }

    /// <summary>SameSite attribute for both cookies. Default <see cref="SameSiteMode.Strict"/>.</summary>
    public SameSiteMode CookieSameSite { get; set; } = SameSiteMode.Strict;

    /// <summary>
    /// Origins allowed to establish a session and to send cookie-authenticated mutations (compared to the
    /// <c>Origin</c> header). <c>Sec-Fetch-Site: same-origin</c> is also accepted. Empty means no Origin is allowed
    /// (cookie mutations then require <c>Sec-Fetch-Site: same-origin</c>).
    /// </summary>
    public List<string> AllowedOrigins { get; set; } = [];

    /// <summary>Whether token-exchange login is enabled (the flag itself; default is off).</summary>
    public static bool SessionLoginEnabled(SessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.AllowSessionLogin;
    }

    /// <summary>Secure flag: explicit setting, else true outside Development.</summary>
    public static bool EffectiveCookieSecure(SessionOptions options, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        return options.CookieSecure ?? !environment.IsDevelopment();
    }
}
