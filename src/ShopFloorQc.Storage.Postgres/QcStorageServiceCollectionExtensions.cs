using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ShopFloorQc.Storage.Postgres;

/// <summary>Registers the configured <see cref="IQcStore"/> (section <c>Storage</c>, connection string <c>ShopFloorQc</c>).</summary>
public static class QcStorageServiceCollectionExtensions
{
    /// <summary>
    /// Register the store selected by <c>Storage:Provider</c> (or <paramref name="defaultProvider"/>) and bind
    /// <see cref="StorageOptions"/>. Returns the provider in effect. For <see cref="StorageProvider.Postgres"/> the
    /// connection string must be set; otherwise this throws so the host fails at start-up.
    /// </summary>
    public static StorageProvider AddQcStorage(this IServiceCollection services, IConfiguration configuration, StorageProvider defaultProvider)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(StorageOptions.SectionName);
        services.AddOptions<StorageOptions>().Bind(section).ValidateDataAnnotations().ValidateOnStart();
        var provider = section.GetValue<StorageProvider?>(nameof(StorageOptions.Provider)) ?? defaultProvider;

        switch (provider)
        {
            case StorageProvider.None:
                break;
            case StorageProvider.InMemory:
                services.AddSingleton<IQcStore, InMemoryQcStore>();
                break;
            case StorageProvider.Postgres:
                var connectionString = configuration.GetConnectionString(StorageOptions.ConnectionStringName);
                if (string.IsNullOrWhiteSpace(connectionString))
                {
                    throw new InvalidOperationException(
                        $"Storage:Provider is Postgres but ConnectionStrings:{StorageOptions.ConnectionStringName} is not set. " +
                        $"Set the environment variable ConnectionStrings__{StorageOptions.ConnectionStringName} or use dotnet user-secrets.");
                }

                services.AddPostgresQcStore(connectionString);
                if (section.GetValue<bool>(nameof(StorageOptions.MigrateOnStartup)))
                {
                    services.AddHostedService<QcMigrationHostedService>();
                }

                break;
            default:
                throw new InvalidOperationException($"Unknown Storage:Provider '{provider}'.");
        }

        return provider;
    }

    /// <summary>Register <see cref="EfQcStore"/> and a pooled <see cref="QcDbContext"/> factory for PostgreSQL.</summary>
    public static IServiceCollection AddPostgresQcStore(this IServiceCollection services, string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        services.AddPooledDbContextFactory<QcDbContext>(o => o.UseNpgsql(connectionString));
        services.AddSingleton<IQcStore, EfQcStore>();
        return services;
    }

    /// <summary>Apply pending migrations (idempotent).</summary>
    public static async Task MigrateQcDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken)
    {
        var factory = services.GetRequiredService<IDbContextFactory<QcDbContext>>();
        var db = await factory.CreateDbContextAsync(cancellationToken).ConfigureAwait(false);
        await using (db.ConfigureAwait(false))
        {
            await db.Database.MigrateAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>Applies EF Core migrations before the other hosted services start (<c>Storage:MigrateOnStartup</c>).</summary>
internal sealed partial class QcMigrationHostedService(IServiceProvider services, ILogger<QcMigrationHostedService> logger) : IHostedService
{
    public async Task StartAsync(CancellationToken cancellationToken)
    {
        LogMigrating(logger);
        await services.MigrateQcDatabaseAsync(cancellationToken).ConfigureAwait(false);
        LogMigrated(logger);
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    [LoggerMessage(EventId = 3000, Level = LogLevel.Information, Message = "Applying database migrations")]
    private static partial void LogMigrating(ILogger logger);

    [LoggerMessage(EventId = 3001, Level = LogLevel.Information, Message = "Database schema is up to date")]
    private static partial void LogMigrated(ILogger logger);
}
