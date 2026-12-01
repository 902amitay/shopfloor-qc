using Microsoft.AspNetCore.Http;

namespace ShopFloorQc.Api;

/// <summary>
/// Dashboard same-origin session cookies (#20). Section <c>Authentication:Session</c>.
/// A Development (or explicitly configured) token-exchange login sets an HttpOnly session cookie; OIDC remains a
/// follow-up. Defaults are fail-closed: token login is off unless enabled, the session lifetime is at most
/// <see cref="MaxLifetimeMinutes"/> minutes, and the cookie is Secure outside Development (and outside the local
/// compose <see cref="DemoEnvironmentName"/> stack, which needs an explicit opt-in).
/// </summary>
public sealed partial class SessionOptions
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
    /// Environment name used by the local compose HTTP demo. It is not Development (JWT configuration is still
    /// required, OpenAPI stays closed, login Origin checks stay fail-closed) and not Production or Staging
    /// (which always refuse non-Secure cookies).
    /// </summary>
    public const string DemoEnvironmentName = "Demo";

    /// <summary>Default and maximum session-token lifetime in minutes.</summary>
    public const int MaxLifetimeMinutes = 15;

    /// <summary>Minimum accepted <see cref="LifetimeMinutes"/>.</summary>
    public const int MinLifetimeMinutes = 1;

    /// <summary>
    /// Lifetime of a newly issued session token, in minutes. Default and maximum are
    /// <see cref="MaxLifetimeMinutes"/>. Values outside <see cref="MinLifetimeMinutes"/>–
    /// <see cref="MaxLifetimeMinutes"/> refuse to start (they are not clamped).
    /// </summary>
    public int LifetimeMinutes { get; set; } = MaxLifetimeMinutes;

    /// <summary>
    /// When true, non-Secure cookies are allowed in the <see cref="DemoEnvironmentName"/> environment only, and
    /// only together with an explicit <see cref="CookieSecure"/> of <c>false</c>. Production and Staging always
    /// refuse this. The API logs a warning whenever cookies are not Secure.
    /// </summary>
    public bool AllowInsecureCookies { get; set; }

    /// <summary>
    /// When true, <c>POST /api/v1/session</c> accepts a JWT in the body and sets the session cookie.
    /// Default is <c>false</c>. Enable it in Development (see <c>appsettings.Development.json</c>) or, for a local
    /// compose demo without an identity provider, set it explicitly. Production stays disabled unless configured.
    /// A future OIDC login replaces this exchange; do not treat this as a production identity provider.
    /// </summary>
    public bool AllowSessionLogin { get; set; }

    /// <summary>
    /// Secure flag for the session and CSRF cookies. When unset, cookies are Secure outside Development and not
    /// Secure in Development (HTTP). Non-Secure cookies in any non-Development environment refuse to start, except
    /// the local compose demo (<see cref="DemoEnvironmentName"/> plus <see cref="AllowInsecureCookies"/>), which
    /// must set this to <c>false</c> explicitly.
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

    /// <summary>True when <paramref name="environment"/> is the local compose demo environment.</summary>
    public static bool IsDemo(IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        return environment.IsEnvironment(DemoEnvironmentName);
    }

    /// <summary>
    /// Validate lifetime and the Secure-cookie policy. Throws on a lifetime outside 1–15 minutes, and when
    /// cookies would not be Secure in Production, Staging, or any other non-Development environment that is not
    /// the opted-in compose demo. Logs a warning whenever cookies are not Secure.
    /// </summary>
    public static void EnsureValid(SessionOptions options, IHostEnvironment environment, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(logger);
        if (options.LifetimeMinutes < MinLifetimeMinutes || options.LifetimeMinutes > MaxLifetimeMinutes)
        {
            throw new InvalidOperationException(
                $"Refusing to start: {SectionName}:{nameof(LifetimeMinutes)} must be between {MinLifetimeMinutes} and {MaxLifetimeMinutes} (inclusive), not {options.LifetimeMinutes}.");
        }

        var secure = EffectiveCookieSecure(options, environment);
        if (secure)
        {
            return;
        }

        if (environment.IsDevelopment())
        {
            LogInsecureCookiesDevelopment(logger);
            return;
        }

        if (options.AllowInsecureCookies && options.CookieSecure is false && IsDemo(environment))
        {
            LogInsecureCookiesDemo(logger, SectionName + ":" + nameof(AllowInsecureCookies), environment.EnvironmentName);
            return;
        }

        throw new InvalidOperationException(
            $"Refusing to start: session cookies must be Secure outside Development. " +
            $"{SectionName}:{nameof(CookieSecure)}=false is allowed only in Development, or in the {DemoEnvironmentName} " +
            $"environment with {SectionName}:{nameof(AllowInsecureCookies)}=true (the local compose HTTP demo).");
    }

    [LoggerMessage(EventId = 20, Level = LogLevel.Warning, Message = "Session cookies are not Secure. This is allowed in Development for local HTTP, and in the local compose demo only.")]
    private static partial void LogInsecureCookiesDevelopment(ILogger logger);

    [LoggerMessage(EventId = 21, Level = LogLevel.Warning, Message = "Session cookies are not Secure. {Flag} is set for the {Env} environment, which is only for the local compose HTTP stack. Do not use this in Production or Staging.")]
    private static partial void LogInsecureCookiesDemo(ILogger logger, string flag, string env);
}
