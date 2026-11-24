using Microsoft.Extensions.Diagnostics.HealthChecks;
using ShopFloorQc.Storage;

namespace ShopFloorQc.Api;

/// <summary>Readiness: the QC store answers a ping.</summary>
public sealed class StoreHealthCheck(IQcStore store) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            return await store.PingAsync(cancellationToken).ConfigureAwait(false)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("Store did not answer.");
        }
#pragma warning disable CA1031 // A failing dependency must be reported as unhealthy, never thrown.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return HealthCheckResult.Unhealthy("Store ping failed.", ex);
        }
    }
}
