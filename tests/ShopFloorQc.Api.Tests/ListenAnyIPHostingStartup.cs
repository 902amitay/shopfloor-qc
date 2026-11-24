using System.Globalization;
using Microsoft.AspNetCore.Hosting;

[assembly: HostingStartup(typeof(ShopFloorQc.Api.Tests.ListenAnyIPHostingStartup))]

namespace ShopFloorQc.Api.Tests;

/// <summary>
/// Test-only hosting startup: makes the real API process bind all interfaces through code (ListenAnyIP), which the
/// configuration check cannot see, so the run-time bound-address guard and the process exit code can be tested.
/// Loaded only when a test sets ASPNETCORE_HOSTINGSTARTUPASSEMBLIES=ShopFloorQc.Api.Tests and starts the API with
/// this test assembly's deps file; it is not part of the API.
/// </summary>
public sealed class ListenAnyIPHostingStartup : IHostingStartup
{
    /// <summary>Environment variable with the port to bind on all interfaces.</summary>
    public const string PortVariable = "SHOPFLOORQC_TEST_LISTEN_ANY_PORT";

    /// <inheritdoc />
    public void Configure(IWebHostBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var port = Environment.GetEnvironmentVariable(PortVariable);
        if (!string.IsNullOrEmpty(port))
        {
            builder.ConfigureKestrel(o => o.ListenAnyIP(int.Parse(port, CultureInfo.InvariantCulture)));
        }
    }
}
