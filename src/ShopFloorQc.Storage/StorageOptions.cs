using System.ComponentModel.DataAnnotations;

namespace ShopFloorQc.Storage;

/// <summary>Which <see cref="IQcStore"/> implementation a host uses.</summary>
public enum StorageProvider
{
    /// <summary>No store (gateway only: measurements are not persisted).</summary>
    None,

    /// <summary>In-process <see cref="InMemoryQcStore"/> (tests, local development).</summary>
    InMemory,

    /// <summary>PostgreSQL through EF Core (shared between gateway and API).</summary>
    Postgres,
}

/// <summary>
/// Storage settings (section <c>Storage</c>). The connection string is read from
/// <c>ConnectionStrings:ShopFloorQc</c>: set it with the environment variable <c>ConnectionStrings__ShopFloorQc</c>
/// or user-secrets, never in a committed appsettings file.
/// </summary>
public sealed class StorageOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Storage";

    /// <summary>Name of the connection string.</summary>
    public const string ConnectionStringName = "ShopFloorQc";

    /// <summary>Provider; when unset the host's default applies (API: InMemory, gateway: None).</summary>
    public StorageProvider? Provider { get; set; }

    /// <summary>Apply pending EF Core migrations when the host starts (Postgres only). Default false.</summary>
    public bool MigrateOnStartup { get; set; }

    /// <summary>Gateway: maximum queued records waiting to be written; oldest are dropped when full.</summary>
    [Range(100, 1_000_000)]
    public int QueueCapacity { get; set; } = 20_000;

    /// <summary>Gateway: maximum records per write batch.</summary>
    [Range(1, 10_000)]
    public int BatchSize { get; set; } = 500;

    /// <summary>Gateway: how often queued records are flushed.</summary>
    [Range(50, 60_000)]
    public int FlushIntervalMs { get; set; } = 1000;

    /// <summary>Gateway: how often device status snapshots are written.</summary>
    [Range(500, 600_000)]
    public int StatusIntervalMs { get; set; } = 5000;

    /// <summary>Gateway: write attempts per batch before it is dropped.</summary>
    [Range(1, 20)]
    public int MaxWriteAttempts { get; set; } = 5;
}
