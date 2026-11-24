using ShopFloorQc.Gateway;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddShopFloorGateway(builder.Configuration);
await builder.Build().RunAsync().ConfigureAwait(false);
