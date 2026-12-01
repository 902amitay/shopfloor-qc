using System.Net.Http.Headers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShopFloorQc.Storage;

namespace ShopFloorQc.Api.Tests;

/// <summary>
/// Test host with a replaceable store and environment. Bearer authentication is configured with a runtime test key
/// (unless <paramref name="configureAuth"/> is false) and clients send a token with <paramref name="clientRole"/>
/// (none when null).
/// </summary>
public sealed class ApiFactory(
    IQcStore store,
    string environment = "Development",
    IReadOnlyDictionary<string, string>? settings = null,
    string? clientRole = ApiAuthentication.Roles.Viewer,
    bool configureAuth = true) : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(environment);
        if (configureAuth)
        {
            foreach (var (key, value) in TestJwt.Settings)
            {
                builder.UseSetting(key, value);
            }
        }

        foreach (var (key, value) in settings ?? new Dictionary<string, string>())
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IQcStore>();
            services.AddSingleton(store);
        });
    }

    protected override void ConfigureClient(HttpClient client)
    {
        ArgumentNullException.ThrowIfNull(client);
        base.ConfigureClient(client);
        if (clientRole is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestJwt.Create([clientRole]));
        }
    }
}
