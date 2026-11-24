using System.Globalization;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Http.Timeouts;
using Microsoft.AspNetCore.RateLimiting;

namespace ShopFloorQc.Api;

/// <summary>
/// Rate limiting and request timeouts (#41), both from the ASP.NET Core shared framework (no extra packages).
/// <list type="bullet">
/// <item>Rate limit: a sliding window per client. Authenticated requests are partitioned by token issuer + subject, so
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

        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.AddPolicy(RateLimitPolicy, context => RateLimitPartition.GetSlidingWindowLimiter(
                PartitionKey(context),
                _ => new SlidingWindowRateLimiterOptions
                {
                    PermitLimit = options.RateLimitPermits,
                    Window = TimeSpan.FromSeconds(options.RateLimitWindowSeconds),
                    SegmentsPerWindow = SegmentsPerWindow,
                    QueueLimit = 0, // reject at once instead of holding connections open
                    AutoReplenishment = true,
                }));
            // The sliding window limiter reports no RetryAfter; a permit comes back at the latest after one segment.
            var segment = TimeSpan.FromSeconds(options.RateLimitWindowSeconds / (double)SegmentsPerWindow);
            o.OnRejected = (context, cancellationToken) => WriteRejectionAsync(context, segment);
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
    /// Behind a reverse proxy the remote address is the proxy's unless forwarded headers are configured (not done here).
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

    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, TimeSpan fallbackRetryAfter)
    {
        var http = context.HttpContext;
        var after = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var wait) ? wait : fallbackRetryAfter;
        http.Response.Headers.RetryAfter = Math.Max(1, (int)Math.Ceiling(after.TotalSeconds)).ToString(CultureInfo.InvariantCulture);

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
