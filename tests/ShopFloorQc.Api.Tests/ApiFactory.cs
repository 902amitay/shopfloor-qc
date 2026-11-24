using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShopFloorQc.Storage;

namespace ShopFloorQc.Api.Tests;

/// <summary>Test host with a replaceable store and environment.</summary>
public sealed class ApiFactory(IQcStore store, string environment = "Development") : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IQcStore>();
            services.AddSingleton(store);
        });
    }
}
