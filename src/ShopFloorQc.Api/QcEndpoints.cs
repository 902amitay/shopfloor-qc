using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Options;
using ShopFloorQc.Storage;

namespace ShopFloorQc.Api;

/// <summary>Read-only QC endpoints under /api/v1.</summary>
public static class QcEndpoints
{
    /// <summary>Map the endpoints.</summary>
    public static IEndpointRouteBuilder MapQcEndpoints(this IEndpointRouteBuilder app)
    {
        var api = app.MapGroup("/api/v1").WithTags("QC").RequireAuthorization(ApiAuthentication.Policies.Viewer);
        api.RequireRateLimiting(ApiProtection.RateLimitPolicy); // 429 per client (#41)
        api.WithRequestTimeout(ApiProtection.TimeoutPolicy);    // 504 and cancelled query on expiry (#41)

        api.MapGet("/devices", ListDevices)
            .WithName("ListDevices")
            .WithSummary("Devices with their last known polling status and characteristics.");

        api.MapGet("/devices/{device}/characteristics", ListCharacteristics)
            .WithName("ListCharacteristics")
            .WithSummary("Characteristics of a device that have stored measurements.");

        api.MapGet("/devices/{device}/characteristics/{characteristic}/measurements", GetMeasurements)
            .WithName("GetMeasurements")
            .WithSummary("Most recent measurements in a time window, oldest first.");

        api.MapGet("/devices/{device}/characteristics/{characteristic}/chart", GetChart)
            .WithName("GetChart")
            .WithSummary("Individuals chart state: limits, points, moving ranges and Western Electric rule hits.");

        api.MapGet("/violations", ListViolations)
            .WithName("ListViolations")
            .WithSummary("Rule violations detected by the gateway, newest first.");

        return app;
    }

    internal static async Task<Ok<DeviceDto[]>> ListDevices(IQcStore store, CancellationToken ct)
    {
        var devices = await store.ListDevicesAsync(ct).ConfigureAwait(false);
        var characteristics = (await store.ListCharacteristicsAsync(null, ct).ConfigureAwait(false))
            .GroupBy(c => c.Device, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(c => c.Characteristic).ToArray(), StringComparer.Ordinal);

        // Devices with data but without a status record (e.g. status not reported yet) are listed as "Unknown".
        var known = devices.Select(d => d.Device).ToHashSet(StringComparer.Ordinal);
        var result = devices
            .Select(d => new DeviceDto(d.Device, d.State, d.LastSuccess, d.LastFreshUpdate, d.ConsecutiveFailures, d.UpdatedAt, characteristics.GetValueOrDefault(d.Device, Array.Empty<string>())))
            .Concat(characteristics.Keys.Where(k => !known.Contains(k)).Select(k => new DeviceDto(k, "Unknown", null, null, 0, DateTimeOffset.MinValue, characteristics[k])))
            .OrderBy(d => d.Device, StringComparer.Ordinal)
            .ToArray();
        return TypedResults.Ok(result);
    }

    internal static async Task<Results<Ok<CharacteristicDto[]>, ValidationProblem, ProblemHttpResult>> ListCharacteristics(string device, IQcStore store, CancellationToken ct)
    {
        var errors = new QueryValidation.Errors().Name("device", device, required: true);
        if (!errors.IsValid)
        {
            return TypedResults.ValidationProblem(errors.AsDictionary());
        }

        var list = await store.ListCharacteristicsAsync(device, ct).ConfigureAwait(false);
        if (list.Count == 0 && !(await store.ListDevicesAsync(ct).ConfigureAwait(false)).Any(d => d.Device == device))
        {
            return NotFound($"Device '{device}' is unknown.");
        }

        return TypedResults.Ok(list.Select(c => new CharacteristicDto(c.Device, c.Characteristic, c.MeasurementCount, c.LastTimestamp)).ToArray());
    }

    internal static async Task<Results<Ok<MeasurementDto[]>, ValidationProblem, ProblemHttpResult>> GetMeasurements(
        string device, string characteristic, DateTimeOffset? from, DateTimeOffset? to, int? limit, IQcStore store, CancellationToken ct)
    {
        var errors = new QueryValidation.Errors().Name("device", device, true).Name("characteristic", characteristic, true);
        var window = errors.Window(from, to, limit, 500, QueryValidation.MaxMeasurementLimit);
        if (!errors.IsValid)
        {
            return TypedResults.ValidationProblem(errors.AsDictionary());
        }

        if (!await ExistsAsync(store, device, characteristic, ct).ConfigureAwait(false))
        {
            return NotFound($"Characteristic '{characteristic}' of device '{device}' is unknown.");
        }

        var data = await store.GetMeasurementsAsync(device, characteristic, window, ct).ConfigureAwait(false);
        return TypedResults.Ok(data.Select(m => new MeasurementDto(m.Timestamp, m.Value)).ToArray());
    }

    internal static async Task<Results<Ok<ChartDto>, ValidationProblem, ProblemHttpResult>> GetChart(
        string device, string characteristic, DateTimeOffset? from, DateTimeOffset? to, int? limit, IQcStore store, IOptions<ApiOptions> options, CancellationToken ct)
    {
        var errors = new QueryValidation.Errors().Name("device", device, true).Name("characteristic", characteristic, true);
        var window = errors.Window(from, to, limit, 200, QueryValidation.MaxMeasurementLimit);
        if (!errors.IsValid)
        {
            return TypedResults.ValidationProblem(errors.AsDictionary());
        }

        if (!await ExistsAsync(store, device, characteristic, ct).ConfigureAwait(false))
        {
            return NotFound($"Characteristic '{characteristic}' of device '{device}' is unknown.");
        }

        var data = await store.GetMeasurementsAsync(device, characteristic, window, ct).ConfigureAwait(false);
        var frozen = await store.GetLimitsAsync(device, characteristic, ct).ConfigureAwait(false);
        return TypedResults.Ok(ChartBuilder.Build(device, characteristic, data, frozen, options.Value.BaselineSize));
    }

    internal static async Task<Results<Ok<ViolationDto[]>, ValidationProblem>> ListViolations(
        string? device, string? characteristic, DateTimeOffset? from, DateTimeOffset? to, int? limit, IQcStore store, CancellationToken ct)
    {
        var errors = new QueryValidation.Errors().Name("device", device, false).Name("characteristic", characteristic, false);
        var window = errors.Window(from, to, limit, 100, QueryValidation.MaxViolationLimit);
        if (characteristic is not null && device is null)
        {
            errors.Add("characteristic", "Requires 'device'.");
        }

        if (!errors.IsValid)
        {
            return TypedResults.ValidationProblem(errors.AsDictionary());
        }

        var list = await store.ListViolationsAsync(device, characteristic, window, ct).ConfigureAwait(false);
        return TypedResults.Ok(list.Select(v => new ViolationDto(v.Device, v.Characteristic, v.Rule, ChartBuilder.RuleName(v.Rule), v.Value, v.Timestamp)).ToArray());
    }

    private static async Task<bool> ExistsAsync(IQcStore store, string device, string characteristic, CancellationToken ct)
        => (await store.ListCharacteristicsAsync(device, ct).ConfigureAwait(false)).Any(c => c.Characteristic == characteristic)
           || await store.GetLimitsAsync(device, characteristic, ct).ConfigureAwait(false) is not null;

    private static ProblemHttpResult NotFound(string detail) => TypedResults.Problem(detail, statusCode: StatusCodes.Status404NotFound, title: "Not found");
}
