using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ShopFloorQc.Storage;

namespace ShopFloorQc.Storage.Postgres;

/// <summary>EF Core model of the QC database (snake_case tables and columns, <c>timestamptz</c> in UTC).</summary>
public sealed class QcDbContext(DbContextOptions<QcDbContext> options) : DbContext(options)
{
    /// <summary>Maximum length of device and characteristic names (matches the gateway's name pattern).</summary>
    public const int NameLength = 100;

    internal DbSet<MeasurementEntity> Measurements => Set<MeasurementEntity>();

    internal DbSet<ViolationEntity> Violations => Set<ViolationEntity>();

    internal DbSet<LimitsEntity> Limits => Set<LimitsEntity>();

    internal DbSet<DeviceStatusEntity> DeviceStatuses => Set<DeviceStatusEntity>();

    internal DbSet<AlertEntity> Alerts => Set<AlertEntity>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<MeasurementEntity>(e =>
        {
            e.ToTable("measurements");
            e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            Names(e);
            e.Property(x => x.Value).HasColumnName("value");
            e.Property(x => x.Timestamp).HasColumnName("ts");
            e.HasIndex(x => new { x.Device, x.Characteristic, x.Timestamp }).HasDatabaseName("ix_measurements_device_characteristic_ts");
        });

        modelBuilder.Entity<ViolationEntity>(e =>
        {
            e.ToTable("violations", t => t.HasCheckConstraint("ck_violations_rule", "rule BETWEEN 1 AND 4"));
            e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            Names(e);
            e.Property(x => x.Rule).HasColumnName("rule");
            e.Property(x => x.Value).HasColumnName("value");
            e.Property(x => x.Timestamp).HasColumnName("ts");
            e.HasIndex(x => x.Timestamp).HasDatabaseName("ix_violations_ts");
            e.HasIndex(x => new { x.Device, x.Characteristic, x.Timestamp }).HasDatabaseName("ix_violations_device_characteristic_ts");
        });

        modelBuilder.Entity<LimitsEntity>(e =>
        {
            e.ToTable("spc_limits", t => t.HasCheckConstraint("ck_spc_limits_sigma", "sigma > 0"));
            e.HasKey(x => new { x.Device, x.Characteristic });
            Names(e);
            e.Property(x => x.Center).HasColumnName("center");
            e.Property(x => x.Sigma).HasColumnName("sigma");
            e.Property(x => x.Ucl).HasColumnName("ucl");
            e.Property(x => x.Lcl).HasColumnName("lcl");
            e.Property(x => x.MrUcl).HasColumnName("mr_ucl");
            e.Property(x => x.BaselineSize).HasColumnName("baseline_size");
            e.Property(x => x.EstablishedAt).HasColumnName("established_at");
        });

        modelBuilder.Entity<DeviceStatusEntity>(e =>
        {
            e.ToTable("device_status");
            e.HasKey(x => x.Device);
            e.Property(x => x.Device).HasColumnName("device").HasMaxLength(NameLength);
            e.Property(x => x.State).HasColumnName("state").HasMaxLength(32);
            e.Property(x => x.LastSuccess).HasColumnName("last_success");
            e.Property(x => x.LastFreshUpdate).HasColumnName("last_fresh_update");
            e.Property(x => x.ConsecutiveFailures).HasColumnName("consecutive_failures");
            e.Property(x => x.UpdatedAt).HasColumnName("updated_at");
        });

        modelBuilder.Entity<AlertEntity>(e =>
        {
            e.ToTable("alerts", t =>
            {
                t.HasCheckConstraint("ck_alerts_rule", "rule BETWEEN 1 AND 4");
                t.HasCheckConstraint("ck_alerts_severity", "severity IN ('High', 'Medium')");
                t.HasCheckConstraint("ck_alerts_state", "state IN ('Open', 'Acknowledged')");
            });
            e.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
            e.Property(x => x.ViolationId).HasColumnName("violation_id");
            e.HasIndex(x => x.ViolationId).IsUnique().HasDatabaseName("ix_alerts_violation_id");
            e.HasOne<ViolationEntity>().WithMany().HasForeignKey(x => x.ViolationId).OnDelete(DeleteBehavior.Restrict);
            Names(e);
            e.Property(x => x.Rule).HasColumnName("rule");
            e.Property(x => x.Severity).HasColumnName("severity").HasMaxLength(16);
            e.Property(x => x.Value).HasColumnName("value");
            e.Property(x => x.RaisedAt).HasColumnName("raised_at");
            e.Property(x => x.State).HasColumnName("state").HasMaxLength(16);
            e.Property(x => x.AcknowledgedBy).HasColumnName("acknowledged_by").HasMaxLength(AlertFieldLimits.AcknowledgedByMaxLength);
            e.Property(x => x.AcknowledgedAt).HasColumnName("acknowledged_at");
            e.Property(x => x.Note).HasColumnName("note").HasMaxLength(AlertFieldLimits.NoteMaxLength);
            e.HasIndex(x => new { x.State, x.RaisedAt }).HasDatabaseName("ix_alerts_state_raised_at");
            e.HasIndex(x => new { x.RaisedAt, x.Id }).IsDescending().HasDatabaseName("ix_alerts_raised_at_id");
            e.HasIndex(x => new { x.Device, x.RaisedAt }).HasDatabaseName("ix_alerts_device_raised_at");
            // xmin is a PostgreSQL system column; it is not created by the migration.
            e.Property(x => x.Xmin).HasColumnName("xmin").HasColumnType("xid").ValueGeneratedOnAddOrUpdate().IsConcurrencyToken();
        });
    }

    private static void Names<T>(EntityTypeBuilder<T> e)
        where T : class
    {
        e.Property<string>("Device").HasColumnName("device").HasMaxLength(NameLength);
        e.Property<string>("Characteristic").HasColumnName("characteristic").HasMaxLength(NameLength);
    }
}
