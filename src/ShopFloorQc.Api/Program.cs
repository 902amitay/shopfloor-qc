using ShopFloorQc.Api;

var builder = WebApplication.CreateBuilder(args);
builder.AddShopFloorApi();
var app = builder.Build();
app.UseShopFloorApi();
var exposureGuard = app.Services.GetRequiredService<BoundAddressGuard>(); // resolved before RunAsync disposes the provider
await app.RunAsync().ConfigureAwait(false);
return exposureGuard.Failed ? BoundAddressGuard.ExitCode : 0;

/// <summary>Entry point (public for WebApplicationFactory).</summary>
public partial class Program;
