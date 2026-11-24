using ShopFloorQc.Api;

var builder = WebApplication.CreateBuilder(args);
builder.AddShopFloorApi();
var app = builder.Build();
app.UseShopFloorApi();
await app.RunAsync().ConfigureAwait(false);

/// <summary>Entry point (public for WebApplicationFactory).</summary>
public partial class Program;
