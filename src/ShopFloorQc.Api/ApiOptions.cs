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
}
