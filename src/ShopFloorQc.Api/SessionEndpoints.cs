using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace ShopFloorQc.Api;

/// <summary>Same-origin session endpoints: token exchange, status, and logout.</summary>
public static class SessionEndpoints
{
    /// <summary>Maximum JWT length accepted by the token-exchange login (bytes of the string).</summary>
    public const int MaxTokenLength = 8192;

    /// <summary>Map <c>/api/v1/session</c> routes. Login is anonymous and fail-closed when token login is disabled.</summary>
    public static IEndpointRouteBuilder MapSessionEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/v1/session").WithTags("Session");
        group.RequireRateLimiting(ApiProtection.RateLimitPolicy);
        group.WithRequestTimeout(ApiProtection.TimeoutPolicy);

        group.MapPost("/", Login)
            .WithName("CreateSession")
            .WithSummary("Exchange a JWT for an HttpOnly session cookie (Development or explicitly configured).")
            .AllowAnonymous()
            .Accepts<SessionLoginRequest>("application/json");

        group.MapPost("/logout", Logout)
            .WithName("LogoutSession")
            .WithSummary("Clear the session and CSRF cookies.")
            .AllowAnonymous();

        group.MapGet("/", GetSession)
            .WithName("GetSession")
            .WithSummary("Whether a session or bearer credential is authenticated, without returning the token.")
            .AllowAnonymous();

        return app;
    }

    internal static async Task<Results<Ok<SessionDto>, ValidationProblem, ProblemHttpResult>> Login(
        SessionLoginRequest? body,
        HttpContext http,
        IOptionsMonitor<JwtBearerOptions> jwtOptions,
        IOptions<SessionOptions> sessionOptions,
        IHostEnvironment environment,
        CancellationToken ct)
    {
        var options = sessionOptions.Value;
        if (!SessionOptions.SessionLoginEnabled(options))
        {
            return TypedResults.Problem("Token-exchange login is disabled.", statusCode: StatusCodes.Status404NotFound, title: "Not found");
        }

        if (!SessionCsrf.LoginOriginIsAllowed(http.Request, options, environment))
        {
            return TypedResults.Problem("The request origin is not allowed to create a session.", statusCode: StatusCodes.Status403Forbidden, title: "Forbidden");
        }

        var token = body?.Token;
        if (string.IsNullOrWhiteSpace(token))
        {
            var errors = new QueryValidation.Errors();
            errors.Add("token", "Required.");
            return TypedResults.ValidationProblem(errors.AsDictionary());
        }

        if (token.Length > MaxTokenLength)
        {
            var errors = new QueryValidation.Errors();
            errors.Add("token", $"Must be at most {MaxTokenLength} characters.");
            return TypedResults.ValidationProblem(errors.AsDictionary());
        }

        var bearer = jwtOptions.Get(JwtBearerDefaults.AuthenticationScheme);
        var handler = bearer.TokenHandlers.First();
        var result = await handler.ValidateTokenAsync(token, bearer.TokenValidationParameters).ConfigureAwait(false);
        if (!result.IsValid || result.SecurityToken is null)
        {
            return TypedResults.Problem("The access token is invalid.", statusCode: StatusCodes.Status401Unauthorized, title: "Unauthorized");
        }

        var expiresAt = ExpiresAt(result.SecurityToken);
        var csrf = SessionCookies.NewCsrfToken();
        http.Response.Cookies.Append(SessionOptions.SessionCookieName, token, SessionCookies.SessionCookie(options, environment, expiresAt));
        http.Response.Cookies.Append(SessionOptions.CsrfCookieName, csrf, SessionCookies.CsrfCookie(options, environment, expiresAt));
        return TypedResults.Ok(new SessionDto(true, Role(result.ClaimsIdentity), expiresAt, csrf));
    }

    internal static Ok<SessionDto> Logout(HttpContext http, IOptions<SessionOptions> sessionOptions, IHostEnvironment environment)
    {
        var options = sessionOptions.Value;
        http.Response.Cookies.Append(SessionOptions.SessionCookieName, string.Empty, SessionCookies.Clear(options, environment, httpOnly: true));
        http.Response.Cookies.Append(SessionOptions.CsrfCookieName, string.Empty, SessionCookies.Clear(options, environment, httpOnly: false));
        return TypedResults.Ok(new SessionDto(false, null, null, null));
    }

    internal static SessionDto GetSession(HttpContext http)
    {
        var user = http.User;
        if (user.Identity?.IsAuthenticated != true)
        {
            return new SessionDto(false, null, null, null);
        }

        DateTimeOffset? exp = null;
        var expClaim = user.FindFirst("exp")?.Value;
        if (long.TryParse(expClaim, out var seconds))
        {
            exp = DateTimeOffset.FromUnixTimeSeconds(seconds);
        }

        return new SessionDto(true, Role(user.Identities.FirstOrDefault()), exp, null);
    }

    private static DateTimeOffset ExpiresAt(SecurityToken token) =>
        token.ValidTo == DateTime.MinValue
            ? DateTimeOffset.UtcNow.AddMinutes(10)
            : new DateTimeOffset(DateTime.SpecifyKind(token.ValidTo, DateTimeKind.Utc));

    private static string? Role(System.Security.Claims.ClaimsIdentity? identity)
    {
        var role = identity?.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value ?? identity?.FindFirst("role")?.Value;
        return string.IsNullOrEmpty(role) ? null : role;
    }
}

/// <summary>Body of <c>POST /api/v1/session</c>. The token is not returned and is never stored by the dashboard script.</summary>
public sealed record SessionLoginRequest(string? Token);

/// <summary>Session status. <see cref="CsrfToken"/> is only set when a new session is created; the JWT is never included.</summary>
public sealed record SessionDto(bool Authenticated, string? Role, DateTimeOffset? ExpiresAt, string? CsrfToken);
