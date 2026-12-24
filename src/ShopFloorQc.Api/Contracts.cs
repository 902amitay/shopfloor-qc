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

/// <summary>
/// An alert raised from a stored rule violation. <c>Severity</c> is a static mapping of the Western Electric rule
/// (rule 1 = High, rules 2-4 = Medium; a product choice, configurable later with #10). <c>State</c> is
/// <c>Open</c> or <c>Acknowledged</c>.
/// </summary>
public sealed record AlertDto(
    long Id,
    long ViolationId,
    string Device,
    string Characteristic,
    int Rule,
    string RuleName,
    string Severity,
    double Value,
    DateTimeOffset RaisedAt,
    string State,
    string? AcknowledgedBy,
    DateTimeOffset? AcknowledgedAt,
    string? Note);

/// <summary>Optional body of <c>POST /api/v1/alerts/{id}/acknowledge</c>. <c>AcknowledgedBy</c> is never taken from the body.</summary>
public sealed record AcknowledgeAlertRequest(string? Note);

/// <summary>Capability (Cp/Cpk) of one characteristic against its configured specification limits.</summary>
/// <param name="Device">Device name.</param>
/// <param name="Characteristic">Characteristic name.</param>
/// <param name="Lsl">Configured lower specification limit.</param>
/// <param name="Usl">Configured upper specification limit.</param>
/// <param name="SampleCount">Number of recent measurements used.</param>
/// <param name="Mean">Sample mean, or null with fewer than two measurements.</param>
/// <param name="Sigma">Sample standard deviation used, or null when undefined.</param>
/// <param name="Cp">Potential capability, or null when undefined.</param>
/// <param name="Cpk">Actual capability, or null when undefined.</param>
/// <param name="Status">capable (Cpk &gt;= 1.33), marginal (1.0 &lt;= Cpk &lt; 1.33), incapable (Cpk &lt; 1.0) or insufficient-data.</param>
public sealed record CapabilityDto(
    string Device,
    string Characteristic,
    double Lsl,
    double Usl,
    int SampleCount,
    double? Mean,
    double? Sigma,
    double? Cp,
    double? Cpk,
    string Status);
