using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ShopFloorQc.Api;

/// <summary>
/// Rate limiting and request timeouts (#41), both from the ASP.NET Core shared framework (no extra packages).
/// <list type="bullet">
/// <item>Rate limit: a sliding window per client (<see cref="ClientSlidingWindowLimiter"/>, on the keyed
/// <see cref="TimeProvider"/> <see cref="RateLimitPolicy"/>). Authenticated requests are partitioned by token issuer + subject, so
/// one user cannot exhaust another user's budget; anything else (no or invalid token) by remote IP address. Rejections
/// are 429 problem details with <c>Retry-After</c>.</item>
/// <item>Request timeout: every <c>/api/v1</c> request gets a deadline. On expiry the request's cancellation token
/// (<see cref="HttpContext.RequestAborted"/>, bound to the endpoints' <see cref="CancellationToken"/>) is cancelled, which
/// cancels the store call and its EF Core / Npgsql query, and the client gets 504 problem details.</item>
/// </list>
/// Health endpoints are exempt from both, so container health checks are never throttled.
/// </summary>
public static partial class ApiProtection
{
    /// <summary>Rate limiter policy for the API endpoints.</summary>
    public const string RateLimitPolicy = "per-client";

    /// <summary>Request timeout policy for the API endpoints.</summary>
    public const string TimeoutPolicy = "api";

    private const int SegmentsPerWindow = 6;

    /// <summary>Register the rate limiter and request timeouts from <see cref="ApiOptions"/>.</summary>
    public static IServiceCollection AddShopFloorProtection(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var options = configuration.GetSection(ApiOptions.SectionName).Get<ApiOptions>() ?? new ApiOptions();

        var window = TimeSpan.FromSeconds(options.RateLimitWindowSeconds);
        services.TryAddKeyedSingleton(RateLimitPolicy, TimeProvider.System);
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(RateLimitPolicy, context =>
            {
                var clock = context.RequestServices.GetRequiredKeyedService<TimeProvider>(RateLimitPolicy);
                return RateLimitPartition.Get(
                    PartitionKey(context),
                    _ => new ClientSlidingWindowLimiter(options.RateLimitPermits, window, SegmentsPerWindow, clock));
            });
            o.OnRejected = (context, cancellationToken) => WriteRejectionAsync(context, window);
        });

        services.AddRequestTimeouts(o => o.AddPolicy(TimeoutPolicy, new RequestTimeoutPolicy
        {
            Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds),
            TimeoutStatusCode = StatusCodes.Status504GatewayTimeout,
            WriteTimeoutResponse = WriteTimeoutAsync,
        }));
        return services;
    }

    /// <summary>
    /// Partition key: <c>user:{issuer}|{sub}</c> for an authenticated request, else <c>ip:{remote address}</c>.
    /// Forwarded headers (<c>X-Forwarded-For</c>, <c>X-Real-IP</c>, <c>Forwarded</c>) are deliberately ignored: they are
    /// client-controlled, so a client could rotate them to escape the limit. Behind a reverse proxy the remote address
    /// is the proxy's (no trusted-proxy configuration yet).
    /// </summary>
    public static string PartitionKey(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var user = context.User;
        if (user.Identity?.IsAuthenticated == true)
        {
            var subject = user.FindFirst(ClaimTypes.NameIdentifier) ?? user.FindFirst("sub");
            if (subject is not null)
            {
                return $"user:{subject.Issuer}|{subject.Value}";
            }
        }

        return $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
    }

    /// <summary>
    /// <c>Retry-After</c> in whole seconds: the lease's <see cref="MetadataName.RetryAfter"/> when the limiter reports one,
    /// otherwise the full window (the longest a sliding-window permit can stay in use). Rounded up, at least 1.
    /// </summary>
    public static int RetryAfterSeconds(RateLimitLease lease, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(lease);
        var after = lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : window;
        return (int)Math.Max(1, Math.Ceiling(after.TotalSeconds));
    }

    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, TimeSpan window)
    {
        var http = context.HttpContext;
        http.Response.Headers.RetryAfter = RetryAfterSeconds(context.Lease, window).ToString(CultureInfo.InvariantCulture);

        LogRejected(http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ApiProtection)), PartitionKind(http), http.Request.Path);
        await WriteProblemAsync(http, StatusCodes.Status429TooManyRequests, "Too many requests. Retry after the time in the Retry-After header.", "https://www.rfc-editor.org/rfc/rfc6585#section-4").ConfigureAwait(false);
    }

    private static async Task WriteTimeoutAsync(HttpContext http)
    {
        LogTimedOut(http.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ApiProtection)), http.Request.Path);
        await WriteProblemAsync(http, StatusCodes.Status504GatewayTimeout, "The request took too long and was cancelled.").ConfigureAwait(false);
    }

    private static async Task WriteProblemAsync(HttpContext http, int status, string detail, string? type = null)
    {
        http.Response.StatusCode = status;
        var problems = http.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problems.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = http,
            ProblemDetails = { Status = status, Detail = detail, Type = type },
        }).ConfigureAwait(false);
    }

    // Only the kind of partition is logged, not the subject or address.
    private static string PartitionKind(HttpContext http) => PartitionKey(http).StartsWith("user:", StringComparison.Ordinal) ? "user" : "ip";

    [LoggerMessage(EventId = 41, Level = LogLevel.Warning, Message = "Rate limit exceeded ({PartitionKind} partition) on {Path}")]
    private static partial void LogRejected(ILogger logger, string partitionKind, PathString path);

    [LoggerMessage(EventId = 42, Level = LogLevel.Warning, Message = "Request timed out on {Path}; the request and its database query were cancelled")]
    private static partial void LogTimedOut(ILogger logger, PathString path);
}
