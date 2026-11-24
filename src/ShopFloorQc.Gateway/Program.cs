using ShopFloorQc.Gateway;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddOptions<GatewayOptions>()
    .Bind(builder.Configuration.GetSection(GatewayOptions.SectionName))
    .ValidateDataAnnotations()
    .Validate(o => o.Devices.All(d => !string.IsNullOrWhiteSpace(d.Name) && d.PollIntervalMs >= 10 && d.RegisterCount is >= 1 and <= 125), "Each device needs a Name, PollIntervalMs >= 10 and RegisterCount 1..125.")
    .ValidateOnStart();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<MeasurementChannel>();
builder.Services.AddSingleton<IRegisterReaderFactory, FluentModbusRegisterReaderFactory>();
builder.Services.AddHostedService<PollingService>();
builder.Services.AddHostedService<SpcMonitorService>();

await builder.Build().RunAsync().ConfigureAwait(false);
