using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using ShopFloorQc.Storage.Postgres;

namespace ShopFloorQc.Storage.Tests;

public class AlertPostgresTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [PostgresFact]
    public async Task Migration_OnPopulatedDatabase_BackfillsOpenAlerts()
    {
        await using var db = await PostgresTestDatabase.CreateAsync(migrate: false);
        await using var context = db.CreateContext();
        await context.Database.MigrateAsync("20261124165039_InitialSchema");

        await using (var conn = new NpgsqlConnection(db.ConnectionString))
        {
            await conn.OpenAsync();
            await using var cmd = new NpgsqlCommand(
                """
                INSERT INTO violations (device, characteristic, rule, value, ts)
                VALUES
                    ('press-01', 'bore', 1, 26, TIMESTAMPTZ '2026-12-01 08:00:30+00'),
                    ('lathe-02', 'od', 2, 10.5, TIMESTAMPTZ '2026-12-01 08:00:25+00');
                """,
                conn);
            Assert.Equal(2, await cmd.ExecuteNonQueryAsync());
        }

        await context.Database.MigrateAsync();

        var store = db.CreateStore();
        var alerts = await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default);
        Assert.Equal([1, 2], alerts.Select(a => a.Rule));
        Assert.Equal([AlertSeverity.High, AlertSeverity.Medium], alerts.Select(a => a.Severity));
        Assert.All(alerts, a => Assert.Equal(AlertStates.Open, a.State));
        Assert.Equal(2, (await store.ListViolationsAsync(null, null, new QueryWindow(null, null, 10), default)).Count);
    }

    [PostgresFact]
    public async Task DownMigration_DropsAlerts_AndKeepsViolations()
    {
        await using var db = await PostgresTestDatabase.CreateAsync();
        var store = db.CreateStore();
        await store.AddViolationsAsync([new ViolationRecord("press-01", "bore", 1, 26, T0)], default);
        Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default));

        await using var context = db.CreateContext();
        await context.GetService<IMigrator>().MigrateAsync("20261124165039_InitialSchema");

        var tables = await context.Database
            .SqlQuery<string>($"SELECT table_name AS \"Value\" FROM information_schema.tables WHERE table_schema = 'public' ORDER BY table_name")
            .ToListAsync();
        Assert.DoesNotContain("alerts", tables);
        Assert.Contains("violations", tables);

        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM violations", conn);
        Assert.Equal(1, (long)(await cmd.ExecuteScalarAsync())!);
    }

    [PostgresFact]
    public async Task ConcurrentAcknowledge_OneWinner_SameStoredAck()
    {
        await using var db = await PostgresTestDatabase.CreateAsync();
        var writer = db.CreateStore();
        await writer.AddViolationsAsync([new ViolationRecord("press-01", "bore", 1, 26, T0)], default);
        var id = Assert.Single(await writer.ListAlertsAsync(null, null, new QueryWindow(null, null, 1), default)).Id;

        await using var ctx1 = db.CreateContext();
        await using var ctx2 = db.CreateContext();
        var a1 = await ctx1.Alerts.SingleAsync(a => a.Id == id);
        var a2 = await ctx2.Alerts.SingleAsync(a => a.Id == id);
        a1.State = AlertStates.Acknowledged;
        a1.AcknowledgedBy = "iss|first";
        a1.AcknowledgedAt = T0.AddMinutes(1);
        a2.State = AlertStates.Acknowledged;
        a2.AcknowledgedBy = "iss|second";
        a2.AcknowledgedAt = T0.AddMinutes(2);
        await ctx1.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ctx2.SaveChangesAsync());

        var stored = Assert.Single(await writer.ListAlertsAsync(null, null, new QueryWindow(null, null, 1), default));
        Assert.Equal(("iss|first", T0.AddMinutes(1), AlertStates.Acknowledged), (stored.AcknowledgedBy, stored.AcknowledgedAt, stored.State));

        var storeA = db.CreateStore();
        var storeB = db.CreateStore();
        await writer.AddViolationsAsync([new ViolationRecord("lathe-02", "od", 2, 10.5, T0.AddSeconds(1))], default);
        var openId = (await writer.ListAlertsAsync(AlertStates.Open, null, new QueryWindow(null, null, 10), default)).Single().Id;
        var r1 = storeA.AcknowledgeAlertAsync(openId, "iss|a", "a", T0.AddMinutes(3), default);
        var r2 = storeB.AcknowledgeAlertAsync(openId, "iss|b", "b", T0.AddMinutes(4), default);
        var results = await Task.WhenAll(r1, r2);
        AcknowledgeAlertStatus[] allowed =
        [
            AcknowledgeAlertStatus.Acknowledged,
            AcknowledgeAlertStatus.AlreadyAcknowledged,
            AcknowledgeAlertStatus.ConcurrencyConflict,
        ];
        Assert.All(results, r => Assert.Contains(r.Status, allowed));
        Assert.Contains(results, r => r.Status is AcknowledgeAlertStatus.Acknowledged or AcknowledgeAlertStatus.AlreadyAcknowledged);
        Assert.True(results.Count(r => r.Status == AcknowledgeAlertStatus.Acknowledged) <= 1);

        var after = (await writer.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default)).Single(a => a.Id == openId);
        Assert.Equal(AlertStates.Acknowledged, after.State);
        Assert.Contains(after.AcknowledgedBy, new[] { "iss|a", "iss|b" });
        var expectedNote = after.AcknowledgedBy == "iss|a" ? "a" : "b";
        Assert.Equal(expectedNote, after.Note);
    }

    [PostgresFact]
    public async Task Migration_CreatesListIndexes_AndUniqueViolationId()
    {
        await using var db = await PostgresTestDatabase.CreateAsync();
        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        await using var indexes = new NpgsqlCommand(
            "SELECT indexname FROM pg_indexes WHERE tablename = 'alerts' ORDER BY indexname", conn);
        await using var reader = await indexes.ExecuteReaderAsync();
        var names = new List<string>();
        while (await reader.ReadAsync())
        {
            names.Add(reader.GetString(0));
        }

        Assert.Contains("ix_alerts_violation_id", names);
        Assert.Contains("ix_alerts_state_raised_at", names);
        Assert.Contains("ix_alerts_raised_at_id", names);
        Assert.Contains("ix_alerts_device_raised_at", names);
    }

    [PostgresFact]
    public async Task UniqueViolationId_RejectsASecondAlertForTheSameViolation()
    {
        await using var db = await PostgresTestDatabase.CreateAsync();
        var store = db.CreateStore();
        await store.AddViolationsAsync([new ViolationRecord("press-01", "bore", 1, 26, T0)], default);
        var alert = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 1), default));

        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            """
            INSERT INTO alerts (violation_id, device, characteristic, rule, severity, value, raised_at, state)
            VALUES ($1, 'press-01', 'bore', 1, 'High', 26, TIMESTAMPTZ '2026-12-01 08:00:00+00', 'Open');
            """,
            conn);
        cmd.Parameters.Add(new NpgsqlParameter { Value = alert.ViolationId });
        var ex = await Assert.ThrowsAsync<PostgresException>(() => cmd.ExecuteNonQueryAsync());
        Assert.Equal("23505", ex.SqlState);
        Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default));
    }

    [PostgresFact]
    public async Task AlertsViolationForeignKey_RejectsUnknownId_AndRestrictsDelete()
    {
        await using var db = await PostgresTestDatabase.CreateAsync();
        var store = db.CreateStore();
        await store.AddViolationsAsync([new ViolationRecord("press-01", "bore", 1, 26, T0)], default);
        var alert = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 1), default));

        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        await using var deltype = new NpgsqlCommand(
            """
            SELECT c.confdeltype
            FROM pg_constraint c
            WHERE c.conname = 'FK_alerts_violations_violation_id'
            """,
            conn);
        Assert.Equal("r", (await deltype.ExecuteScalarAsync())!.ToString());

        await using var insert = new NpgsqlCommand(
            """
            INSERT INTO alerts (violation_id, device, characteristic, rule, severity, value, raised_at, state)
            VALUES (999999, 'press-01', 'bore', 1, 'High', 26, TIMESTAMPTZ '2026-12-01 08:00:00+00', 'Open');
            """,
            conn);
        var insertEx = await Assert.ThrowsAsync<PostgresException>(() => insert.ExecuteNonQueryAsync());
        Assert.Equal("23503", insertEx.SqlState);

        await using var delete = new NpgsqlCommand("DELETE FROM violations WHERE id = $1", conn);
        delete.Parameters.Add(new NpgsqlParameter { Value = alert.ViolationId });
        var deleteEx = await Assert.ThrowsAsync<PostgresException>(() => delete.ExecuteNonQueryAsync());
        Assert.Equal("23503", deleteEx.SqlState);

        Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default));
        Assert.Single(await store.ListViolationsAsync(null, null, new QueryWindow(null, null, 10), default));
    }

    [PostgresFact]
    public async Task AddViolations_IsAtomic_WhenTheAlertInsertFails()
    {
        await using var db = await PostgresTestDatabase.CreateAsync();
        await using var conn = new NpgsqlConnection(db.ConnectionString);
        await conn.OpenAsync();
        await using (var setup = new NpgsqlCommand(
            """
            CREATE FUNCTION sfqc_test_refuse_alert() RETURNS trigger AS $$
            BEGIN
                RAISE EXCEPTION 'test: refuse alert insert';
            END;
            $$ LANGUAGE plpgsql;
            CREATE TRIGGER sfqc_test_refuse_alert
                BEFORE INSERT ON alerts
                FOR EACH ROW
                EXECUTE FUNCTION sfqc_test_refuse_alert();
            """,
            conn))
        {
            await setup.ExecuteNonQueryAsync();
        }

        var store = db.CreateStore();
        var ex = await Assert.ThrowsAnyAsync<Exception>(() =>
            store.AddViolationsAsync([new ViolationRecord("press-01", "bore", 1, 26, T0)], default));
        Assert.Contains("refuse alert insert", ex.ToString(), StringComparison.Ordinal);

        await using var v = new NpgsqlCommand("SELECT count(*) FROM violations", conn);
        await using var a = new NpgsqlCommand("SELECT count(*) FROM alerts", conn);
        Assert.Equal(0L, (long)(await v.ExecuteScalarAsync())!);
        Assert.Equal(0L, (long)(await a.ExecuteScalarAsync())!);
    }
}
