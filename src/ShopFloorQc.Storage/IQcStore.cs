namespace ShopFloorQc.Storage;

/// <summary>
/// Persistence boundary between the gateway (writer) and the Web API (reader). Implementations must be safe for
/// concurrent use. Name comparisons are ordinal and case-sensitive; the gateway validates names on start.
/// </summary>
public interface IQcStore
{
    /// <summary>Append measurements.</summary>
    Task AddMeasurementsAsync(IReadOnlyCollection<MeasurementRecord> measurements, CancellationToken cancellationToken);

    /// <summary>Append rule violations and, in the same transaction, an open alert for each one.</summary>
    Task AddViolationsAsync(IReadOnlyCollection<ViolationRecord> violations, CancellationToken cancellationToken);

    /// <summary>Insert or replace the frozen limits of a characteristic.</summary>
    Task UpsertLimitsAsync(LimitsRecord limits, CancellationToken cancellationToken);

    /// <summary>Insert or replace the status of a device.</summary>
    Task UpsertDeviceStatusAsync(DeviceStatusRecord status, CancellationToken cancellationToken);

    /// <summary>Known device statuses, ordered by device name.</summary>
    Task<IReadOnlyList<DeviceStatusRecord>> ListDevicesAsync(CancellationToken cancellationToken);

    /// <summary>Characteristics with stored measurements, optionally for one device, ordered by device then name.</summary>
    Task<IReadOnlyList<CharacteristicSummary>> ListCharacteristicsAsync(string? device, CancellationToken cancellationToken);

    /// <summary>The most recent measurements in the window (at most <see cref="QueryWindow.Limit"/>), returned oldest first.</summary>
    Task<IReadOnlyList<MeasurementRecord>> GetMeasurementsAsync(string device, string characteristic, QueryWindow window, CancellationToken cancellationToken);

    /// <summary>Frozen limits, or null when the baseline is not established yet.</summary>
    Task<LimitsRecord?> GetLimitsAsync(string device, string characteristic, CancellationToken cancellationToken);

    /// <summary>The most recent violations in the window (at most <see cref="QueryWindow.Limit"/>), newest first.</summary>
    Task<IReadOnlyList<ViolationRecord>> ListViolationsAsync(string? device, string? characteristic, QueryWindow window, CancellationToken cancellationToken);

    /// <summary>The most recent alerts in the window (at most <see cref="QueryWindow.Limit"/>), newest first. <paramref name="state"/> is an exact <see cref="AlertStates"/> value, or null for any state.</summary>
    Task<IReadOnlyList<AlertRecord>> ListAlertsAsync(string? state, string? device, QueryWindow window, CancellationToken cancellationToken);

    /// <summary>
    /// Acknowledge an open alert. Already-acknowledged alerts are returned unchanged (the original acknowledger,
    /// time and note are kept). <paramref name="acknowledgedBy"/> is the token issuer and subject, never a client-supplied name.
    /// </summary>
    Task<AcknowledgeAlertResult> AcknowledgeAlertAsync(long id, string acknowledgedBy, string? note, DateTimeOffset acknowledgedAt, CancellationToken cancellationToken);

    /// <summary>Cheap connectivity probe for health checks.</summary>
    Task<bool> PingAsync(CancellationToken cancellationToken);
}
