using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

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
        services.AddHostedService<PollingService>();
        services.AddHostedService<SpcMonitorService>();
        services.AddHostedService<GatewayGauges>();
        services.AddHealthChecks()
            .AddCheck<DeviceHealthCheck>("devices")
            .AddCheck<ChannelHealthCheck>("channel");
        services.AddSingleton<ChannelHealthCheck>();
        services.AddSingleton<IHealthCheckPublisher, HealthStatusLogger>();
        services.Configure<HealthCheckPublisherOptions>(o =>
        {
            o.Delay = TimeSpan.FromSeconds(5);
            o.Period = TimeSpan.FromSeconds(15);
        });
        return services;
    }
}
