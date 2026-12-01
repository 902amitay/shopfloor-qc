using System.ComponentModel.DataAnnotations;

namespace ShopFloorQc.Api;

/// <summary>Web API configuration (section "Api").</summary>
public sealed class ApiOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Api";

    /// <summary>
    /// Baseline size used for provisional limits when the gateway has not stored frozen limits yet.
    /// Should match the gateway's <c>SpcBaselineSize</c>.
    /// </summary>
    [Range(8, 10_000)]
    public int BaselineSize { get; set; } = 25;

    /// <summary>Serve the OpenAPI document at /openapi/v1.json.</summary>
    public bool ExposeOpenApi { get; set; }

    /// <summary>
    /// Allow listening on non-loopback addresses and a wildcard <c>AllowedHosts</c>. There is no TLS yet, so start-up
    /// fails unless this is set explicitly (for example inside a container on a private network).
    /// </summary>
    public bool AllowRemoteAccess { get; set; }

    /// <summary>Requests allowed per client (token issuer + subject, else remote IP) in <see cref="RateLimitWindowSeconds"/>.</summary>
    [Range(1, 100_000)]
    public int RateLimitPermits { get; set; } = 120;

    /// <summary>Sliding rate limit window in seconds.</summary>
    [Range(1, 3_600)]
    public int RateLimitWindowSeconds { get; set; } = 60;

    /// <summary>Deadline for one API request in seconds; on expiry the request and its database query are cancelled (504).</summary>
    [Range(1, 300)]
    public int RequestTimeoutSeconds { get; set; } = 10;
}
