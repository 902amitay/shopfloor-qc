using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace ShopFloorQc.Gateway;

/// <summary>DI registration for the gateway.</summary>
public static class GatewayServiceCollectionExtensions
{
    /// <summary>Register options (validated on start), the measurement channel, readers and hosted services.</summary>
    public static IServiceCollection AddShopFloorGateway(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<GatewayOptions>()
            .Bind(configuration.GetSection(GatewayOptions.SectionName))
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<GatewayOptions>, GatewayOptionsValidator>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<MeasurementChannel>();
        services.AddSingleton<IRegisterReaderFactory, FluentModbusRegisterReaderFactory>();
        services.AddHostedService<PollingService>();
        services.AddHostedService<SpcMonitorService>();
        return services;
    }
}
