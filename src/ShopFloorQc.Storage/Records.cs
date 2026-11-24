namespace ShopFloorQc.Storage;

/// <summary>One stored reading of a characteristic.</summary>
/// <param name="Device">Device name.</param>
/// <param name="Characteristic">Characteristic name (unique per device).</param>
/// <param name="Value">Engineering value.</param>
/// <param name="Timestamp">Gateway poll time (UTC).</param>
public sealed record MeasurementRecord(string Device, string Characteristic, double Value, DateTimeOffset Timestamp);

/// <summary>A Western Electric rule violation detected by the gateway's SPC monitor.</summary>
/// <param name="Device">Device name.</param>
/// <param name="Characteristic">Characteristic name.</param>
/// <param name="Rule">Rule number 1-4.</param>
/// <param name="Value">Value of the reading that completed the pattern.</param>
/// <param name="Timestamp">Time of that reading.</param>
public sealed record ViolationRecord(string Device, string Characteristic, int Rule, double Value, DateTimeOffset Timestamp);

/// <summary>Frozen individuals-chart limits of a characteristic (Phase I baseline).</summary>
public sealed record LimitsRecord(
    string Device,
    string Characteristic,
    double Center,
    double Sigma,
    double Ucl,
    double Lcl,
    double MrUcl,
    int BaselineSize,
    DateTimeOffset EstablishedAt);

/// <summary>Last known polling status of a device, as reported by the gateway.</summary>
public sealed record DeviceStatusRecord(
    string Device,
    string State,
    DateTimeOffset? LastSuccess,
    DateTimeOffset? LastFreshUpdate,
    int ConsecutiveFailures,
    DateTimeOffset UpdatedAt);

/// <summary>A characteristic seen in stored data.</summary>
public sealed record CharacteristicSummary(string Device, string Characteristic, long MeasurementCount, DateTimeOffset? LastTimestamp);

/// <summary>Time window and size limit for queries. <c>From</c> is inclusive, <c>To</c> exclusive.</summary>
public sealed record QueryWindow(DateTimeOffset? From, DateTimeOffset? To, int Limit);
