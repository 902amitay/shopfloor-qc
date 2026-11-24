using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using ShopFloorQc.Storage;
using ShopFloorQc.Storage.Postgres;

namespace ShopFloorQc.Gateway;

/// <summary>DI registration for the gateway.</summary>
public static class GatewayServiceCollectionExtensions
{
    /// <summary>Register options (validated on start), the measurement channel, readers, hosted services, metrics and health checks.</summary>
    public static IServiceCollection AddShopFloorGateway(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<GatewayOptions>()
            .Bind(configuration.GetSection(GatewayOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<GatewayOptions>, GatewayOptionsValidator>();
        services.AddSingleton(TimeProvider.System);
        services.AddMetrics();
        services.AddSingleton<MeasurementChannel>();
        services.AddSingleton<DeviceStatusTracker>();
        services.AddSingleton<IRegisterReaderFactory, FluentModbusRegisterReaderFactory>();

        // Persistence (Storage:Provider, default None). Registered before the pollers so that the optional
        // migration hosted service runs first.
        var provider = services.AddQcStorage(configuration, StorageProvider.None);
        var health = services.AddHealthChecks();
        if (provider != StorageProvider.None)
        {
            services.AddSingleton<PersistenceBuffer>();
            services.AddHostedService<PersistenceService>();
            health.AddCheck<PersistenceHealthCheck>("persistence");
            services.AddSingleton<PersistenceHealthCheck>();
        }

        services.AddHostedService<PollingService>();
        services.AddHostedService<SpcMonitorService>();
        services.AddHostedService<GatewayGauges>();
        health
            .AddCheck<DeviceHealthCheck>("devices")
            .AddCheck<ChannelHealthCheck>("channel");
        services.AddSingleton<ChannelHealthCheck>();
        services.AddSingleton<IHealthCheckPublisher, HealthStatusLogger>();
        services.AddSingleton<IHealthCheckPublisher, HealthFilePublisher>();
        services.Configure<HealthCheckPublisherOptions>(o =>
        {
            o.Delay = TimeSpan.FromSeconds(5);
            o.Period = TimeSpan.FromSeconds(15);
        });
        return services;
    }
}
