namespace ShopFloorQc.Api;

/// <summary>A device and its last known polling status.</summary>
public sealed record DeviceDto(string Device, string State, DateTimeOffset? LastSuccess, DateTimeOffset? LastFreshUpdate, int ConsecutiveFailures, DateTimeOffset UpdatedAt, IReadOnlyList<string> Characteristics);

/// <summary>A characteristic with stored measurements.</summary>
public sealed record CharacteristicDto(string Device, string Characteristic, long MeasurementCount, DateTimeOffset? LastTimestamp);

/// <summary>One measurement.</summary>
public sealed record MeasurementDto(DateTimeOffset Timestamp, double Value);

/// <summary>
/// Individuals-chart limits. <c>Source</c> is "frozen" (established by the gateway) or "provisional" (computed by the
/// API from the oldest points of the response); <c>EstablishedAt</c> is null for provisional limits.
/// </summary>
public sealed record LimitsDto(string Source, double Center, double Sigma, double Ucl, double Lcl, double MrUcl, int BaselineSize, DateTimeOffset? EstablishedAt);

/// <summary>One plotted chart point with the rules it completes.</summary>
public sealed record ChartPointDto(DateTimeOffset Timestamp, double Value, double? MovingRange, IReadOnlyList<int> Rules);

/// <summary>
/// Individuals / moving-range chart state of a characteristic. <c>Status</c> is "in-control", "out-of-control" (any
/// rule violated in the returned points) or "baseline-pending" (not enough varying data for limits).
/// </summary>
public sealed record ChartDto(string Device, string Characteristic, string Status, LimitsDto? Limits, IReadOnlyList<ChartPointDto> Points);

/// <summary>A stored rule violation.</summary>
public sealed record ViolationDto(string Device, string Characteristic, int Rule, string RuleName, double Value, DateTimeOffset Timestamp);
