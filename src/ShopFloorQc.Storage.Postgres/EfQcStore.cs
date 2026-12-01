using Microsoft.EntityFrameworkCore;

namespace ShopFloorQc.Storage.Postgres;

/// <summary>
/// PostgreSQL <see cref="IQcStore"/> via EF Core. Thread-safe: every call uses its own short-lived
/// <see cref="QcDbContext"/> from the factory. Timestamps are stored as UTC <c>timestamptz</c>; upserts use
/// <c>INSERT ... ON CONFLICT</c> with parameters (no string-built SQL).
/// </summary>
public sealed class EfQcStore(IDbContextFactory<QcDbContext> contextFactory) : IQcStore
{
    /// <inheritdoc />
    public async Task AddMeasurementsAsync(IReadOnlyCollection<MeasurementRecord> measurements, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        if (measurements.Count == 0)
        {
            return;
        }

        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            db.Measurements.AddRange(measurements.Select(m => new MeasurementEntity
            {
                Device = m.Device,
                Characteristic = m.Characteristic,
                Value = m.Value,
                Timestamp = m.Timestamp.ToUniversalTime(),
            }));
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task AddViolationsAsync(IReadOnlyCollection<ViolationRecord> violations, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(violations);
        if (violations.Count == 0)
        {
            return;
        }

        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            // Violations and their alerts are written in one transaction so a crash cannot leave a violation without an alert.
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entities = violations.Select(v => new ViolationEntity
            {
                Device = v.Device,
                Characteristic = v.Characteristic,
                Rule = checked((short)v.Rule),
                Value = v.Value,
                Timestamp = v.Timestamp.ToUniversalTime(),
            }).ToList();
            db.Violations.AddRange(entities);
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            db.Alerts.AddRange(entities.Select(v => new AlertEntity
            {
                ViolationId = v.Id,
                Device = v.Device,
                Characteristic = v.Characteristic,
                Rule = v.Rule,
                Severity = AlertSeverity.FromRule(v.Rule),
                Value = v.Value,
                RaisedAt = v.Timestamp,
                State = AlertStates.Open,
            }));
            await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await tx.CommitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task UpsertLimitsAsync(LimitsRecord limits, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(limits);
        var establishedAt = limits.EstablishedAt.ToUniversalTime();
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO spc_limits (device, characteristic, center, sigma, ucl, lcl, mr_ucl, baseline_size, established_at)
                VALUES ({limits.Device}, {limits.Characteristic}, {limits.Center}, {limits.Sigma}, {limits.Ucl}, {limits.Lcl}, {limits.MrUcl}, {limits.BaselineSize}, {establishedAt})
                ON CONFLICT (device, characteristic) DO UPDATE SET
                    center = EXCLUDED.center, sigma = EXCLUDED.sigma, ucl = EXCLUDED.ucl, lcl = EXCLUDED.lcl,
                    mr_ucl = EXCLUDED.mr_ucl, baseline_size = EXCLUDED.baseline_size, established_at = EXCLUDED.established_at
                """,
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task UpsertDeviceStatusAsync(DeviceStatusRecord status, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(status);
        var lastSuccess = status.LastSuccess?.ToUniversalTime();
        var lastFresh = status.LastFreshUpdate?.ToUniversalTime();
        var updatedAt = status.UpdatedAt.ToUniversalTime();
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            await db.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO device_status (device, state, last_success, last_fresh_update, consecutive_failures, updated_at)
                VALUES ({status.Device}, {status.State}, {lastSuccess}, {lastFresh}, {status.ConsecutiveFailures}, {updatedAt})
                ON CONFLICT (device) DO UPDATE SET
                    state = EXCLUDED.state, last_success = EXCLUDED.last_success, last_fresh_update = EXCLUDED.last_fresh_update,
                    consecutive_failures = EXCLUDED.consecutive_failures, updated_at = EXCLUDED.updated_at
                """,
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DeviceStatusRecord>> ListDevicesAsync(CancellationToken cancellationToken)
    {
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var rows = await db.DeviceStatuses.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
            return rows
                .Select(d => new DeviceStatusRecord(d.Device, d.State, d.LastSuccess, d.LastFreshUpdate, d.ConsecutiveFailures, d.UpdatedAt))
                .OrderBy(d => d.Device, StringComparer.Ordinal)
                .ToList();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<CharacteristicSummary>> ListCharacteristicsAsync(string? device, CancellationToken cancellationToken)
    {
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var query = db.Measurements.AsNoTracking();
            if (device is not null)
            {
                query = query.Where(m => m.Device == device);
            }

            var rows = await query
                .GroupBy(m => new { m.Device, m.Characteristic })
                .Select(g => new { g.Key.Device, g.Key.Characteristic, Count = g.LongCount(), Last = g.Max(m => m.Timestamp) })
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            // Ordinal ordering in .NET (database collation order may differ).
            return rows
                .Select(r => new CharacteristicSummary(r.Device, r.Characteristic, r.Count, r.Last))
                .OrderBy(c => c.Device, StringComparer.Ordinal)
                .ThenBy(c => c.Characteristic, StringComparer.Ordinal)
                .ToList();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<MeasurementRecord>> GetMeasurementsAsync(string device, string characteristic, QueryWindow window, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(window);
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var query = db.Measurements.AsNoTracking().Where(m => m.Device == device && m.Characteristic == characteristic);
            query = ApplyWindow(query, window);
            var rows = await query
                .OrderByDescending(m => m.Timestamp)
                .ThenByDescending(m => m.Id)
                .Take(window.Limit)
                .Select(m => new MeasurementRecord(m.Device, m.Characteristic, m.Value, m.Timestamp))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            rows.Reverse();
            return rows;
        }
    }

    /// <inheritdoc />
    public async Task<LimitsRecord?> GetLimitsAsync(string device, string characteristic, CancellationToken cancellationToken)
    {
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            return await db.Limits.AsNoTracking()
                .Where(l => l.Device == device && l.Characteristic == characteristic)
                .Select(l => new LimitsRecord(l.Device, l.Characteristic, l.Center, l.Sigma, l.Ucl, l.Lcl, l.MrUcl, l.BaselineSize, l.EstablishedAt))
                .FirstOrDefaultAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ViolationRecord>> ListViolationsAsync(string? device, string? characteristic, QueryWindow window, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(window);
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var query = db.Violations.AsNoTracking();
            if (device is not null)
            {
                query = query.Where(v => v.Device == device);
            }

            if (characteristic is not null)
            {
                query = query.Where(v => v.Characteristic == characteristic);
            }

            if (window.From is { } from)
            {
                var f = from.ToUniversalTime();
                query = query.Where(v => v.Timestamp >= f);
            }

            if (window.To is { } to)
            {
                var t = to.ToUniversalTime();
                query = query.Where(v => v.Timestamp < t);
            }

            return await query
                .OrderByDescending(v => v.Timestamp)
                .ThenByDescending(v => v.Id)
                .Take(window.Limit)
                .Select(v => new ViolationRecord(v.Device, v.Characteristic, v.Rule, v.Value, v.Timestamp))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<AlertRecord>> ListAlertsAsync(string? state, string? device, QueryWindow window, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(window);
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var query = db.Alerts.AsNoTracking();
            if (state is not null)
            {
                query = query.Where(a => a.State == state);
            }

            if (device is not null)
            {
                query = query.Where(a => a.Device == device);
            }

            if (window.From is { } from)
            {
                var f = from.ToUniversalTime();
                query = query.Where(a => a.RaisedAt >= f);
            }

            if (window.To is { } to)
            {
                var t = to.ToUniversalTime();
                query = query.Where(a => a.RaisedAt < t);
            }

            return await query
                .OrderByDescending(a => a.RaisedAt)
                .ThenByDescending(a => a.Id)
                .Take(window.Limit)
                .Select(a => new AlertRecord(
                    a.Id, a.ViolationId, a.Device, a.Characteristic, a.Rule, a.Severity, a.Value,
                    a.RaisedAt, a.State, a.AcknowledgedBy, a.AcknowledgedAt, a.Note))
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<AcknowledgeAlertResult> AcknowledgeAlertAsync(long id, string acknowledgedBy, string? note, DateTimeOffset acknowledgedAt, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(acknowledgedBy);
        if (acknowledgedBy.Length > AlertFieldLimits.AcknowledgedByMaxLength)
        {
            throw new ArgumentException($"Must be at most {AlertFieldLimits.AcknowledgedByMaxLength} characters.", nameof(acknowledgedBy));
        }

        note = AlertFieldLimits.NormalizeNote(note);
        var at = AlertFieldLimits.TruncateToMicroseconds(acknowledgedAt);
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            var alert = await db.Alerts.FirstOrDefaultAsync(a => a.Id == id, cancellationToken).ConfigureAwait(false);
            if (alert is null)
            {
                return new AcknowledgeAlertResult(AcknowledgeAlertStatus.NotFound, null);
            }

            if (alert.State == AlertStates.Acknowledged)
            {
                return new AcknowledgeAlertResult(AcknowledgeAlertStatus.AlreadyAcknowledged, ToRecord(alert));
            }

            alert.State = AlertStates.Acknowledged;
            alert.AcknowledgedBy = acknowledgedBy;
            alert.AcknowledgedAt = at;
            alert.Note = note;
            try
            {
                await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DbUpdateConcurrencyException)
            {
                return new AcknowledgeAlertResult(AcknowledgeAlertStatus.ConcurrencyConflict, null);
            }

            return new AcknowledgeAlertResult(AcknowledgeAlertStatus.Acknowledged, ToRecord(alert));
        }
    }

    /// <inheritdoc />
    public async Task<bool> PingAsync(CancellationToken cancellationToken)
    {
        var db = await contextFactory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            return await db.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static IQueryable<MeasurementEntity> ApplyWindow(IQueryable<MeasurementEntity> query, QueryWindow window)
    {
        if (window.From is { } from)
        {
            var f = from.ToUniversalTime();
            query = query.Where(m => m.Timestamp >= f);
        }

        if (window.To is { } to)
        {
            var t = to.ToUniversalTime();
            query = query.Where(m => m.Timestamp < t);
        }

        return query;
    }

    private static AlertRecord ToRecord(AlertEntity a) => new(
        a.Id,
        a.ViolationId,
        a.Device,
        a.Characteristic,
        a.Rule,
        a.Severity,
        a.Value,
        a.RaisedAt,
        a.State,
        a.AcknowledgedBy,
        a.AcknowledgedAt,
        a.Note);

}
