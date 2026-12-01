using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace ShopFloorQc.Api.Tests;

/// <summary>
/// Network exposure guard against the real Kestrel server: configuration forms that override <c>Urls</c>
/// (Kestrel endpoints from env or command line, hostname endpoints, HTTPS_PORTS) and the run-time check of the
/// actually bound addresses.
/// </summary>
public class ExposureGuardTests
{
    private static readonly string ApiProjectDir = FindApiProjectDir();

    private static string FindApiProjectDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShopFloorQc.sln")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("solution root not found"), "src", "ShopFloorQc.Api");
    }

    private static int FreeLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private sealed record ApiRun(int? ExitCode, string Output);

    /// <summary>Run the real API executable in Production; returns when it exits or after <paramref name="probe"/>.</summary>
    private static async Task<ApiRun> RunApiAsync(IReadOnlyDictionary<string, string> env, IReadOnlyList<string> args, Func<Task>? probe = null, bool withTestHostingStartup = false)
    {
        var psi = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        if (withTestHostingStartup)
        {
            // Resolve this test assembly from the API process so ListenAnyIPHostingStartup can be loaded.
            psi.ArgumentList.Add("exec");
            psi.ArgumentList.Add("--depsfile");
            psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "ShopFloorQc.Api.Tests.deps.json"));
            psi.ArgumentList.Add("--runtimeconfig");
            psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "ShopFloorQc.Api.runtimeconfig.json"));
            psi.Environment["ASPNETCORE_HOSTINGSTARTUPASSEMBLIES"] = typeof(ListenAnyIPHostingStartup).Assembly.GetName().Name;
        }

        psi.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, "ShopFloorQc.Api.dll"));
        psi.ArgumentList.Add("--contentRoot");
        psi.ArgumentList.Add(ApiProjectDir);
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        foreach (var key in new[] { "ASPNETCORE_URLS", "ASPNETCORE_HTTP_PORTS", "ASPNETCORE_HTTPS_PORTS", "DOTNET_URLS", "ASPNETCORE_ENVIRONMENT", "DOTNET_ENVIRONMENT" })
        {
            psi.Environment.Remove(key);
        }

        psi.Environment["ASPNETCORE_ENVIRONMENT"] = "Production";
        foreach (var (key, value) in TestJwt.EnvironmentVariables)
        {
            psi.Environment[key] = value; // authentication configured, so only the exposure guard can refuse
        }

        foreach (var (key, value) in env)
        {
            psi.Environment[key] = value;
        }

        var output = new StringBuilder();
        using var process = new Process { StartInfo = psi };
        process.OutputDataReceived += (_, e) => { lock (output) { output.AppendLine(e.Data); } };
        process.ErrorDataReceived += (_, e) => { lock (output) { output.AppendLine(e.Data); } };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            if (probe is not null)
            {
                await probe();
                return new ApiRun(null, Snapshot());
            }

            await process.WaitForExitAsync(timeout.Token);
            process.WaitForExit(); // flush redirected output
            return new ApiRun(process.ExitCode, Snapshot());
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }

        string Snapshot()
        {
            lock (output)
            {
                return output.ToString();
            }
        }
    }

    public static TheoryData<string, string> RefusedConfigurations => new()
    {
        { "env", "http://0.0.0.0:{0}" },
        { "cmdline", "http://0.0.0.0:{0}" },
        { "env", "http://shopfloor-host.example:{0}" }, // hostname endpoint: Kestrel binds [::]
        { "cmdline", "http://[::]:{0}" },
    };

    [Theory]
    [MemberData(nameof(RefusedConfigurations))]
    public async Task Process_KestrelEndpointUrl_NonLoopback_RefusesToStart(string form, string urlFormat)
    {
        var url = string.Format(System.Globalization.CultureInfo.InvariantCulture, urlFormat, FreeLoopbackPort());
        var env = new Dictionary<string, string>();
        var args = new List<string>();
        if (form == "env")
        {
            env["Kestrel__Endpoints__Http__Url"] = url;
        }
        else
        {
            args.Add($"--Kestrel:Endpoints:Http:Url={url}");
        }

        var run = await RunApiAsync(env, args);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Matches("Refusing to start: .*(not loopback|binds all interfaces)", run.Output);
        Assert.DoesNotContain("Now listening on", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Process_HttpsPortsAlone_RefusesToStart()
    {
        var run = await RunApiAsync(new Dictionary<string, string> { ["ASPNETCORE_HTTPS_PORTS"] = FreeLoopbackPort().ToString(System.Globalization.CultureInfo.InvariantCulture) }, []);

        Assert.NotEqual(0, run.ExitCode);
        Assert.Matches("Refusing to start: .*(not loopback|binds all interfaces)", run.Output);
        Assert.DoesNotContain("Now listening on", run.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Process_LoopbackKestrelEndpoint_Starts_AndServes()
    {
        // Positive control: the same harness starts and serves when the endpoint is loopback, so the refusals above
        // are caused by the guard and not by the harness.
        var port = FreeLoopbackPort();
        var served = false;
        var run = await RunApiAsync(
            new Dictionary<string, string> { ["Kestrel__Endpoints__Http__Url"] = $"http://127.0.0.1:{port}" },
            [],
            async () =>
            {
                using var client = new HttpClient();
                for (var i = 0; i < 100 && !served; i++)
                {
                    try
                    {
                        using var response = await client.GetAsync(new Uri($"http://127.0.0.1:{port}/health/live"));
                        served = response.StatusCode == HttpStatusCode.OK;
                    }
                    catch (HttpRequestException)
                    {
                        await Task.Delay(200);
                    }
                }
            });

        Assert.True(served, run.Output);
    }

    [Fact]
    public async Task Process_RunTimeGuard_NonLoopbackBind_ExitsWithCode3()
    {
        // Code-level ListenAnyIP passes the configuration check; the run-time guard must stop the process with
        // BoundAddressGuard.ExitCode (3). Fails if Program.cs returns 0 or the guard does not stop the host.
        var port = FreeLoopbackPort();
        var run = await RunApiAsync(
            new Dictionary<string, string> { [ListenAnyIPHostingStartup.PortVariable] = port.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            [],
            withTestHostingStartup: true);

        Assert.Contains($"Now listening on: http://[::]:{port}", run.Output, StringComparison.Ordinal); // the hosting startup took effect
        Assert.Contains("Refusing to serve: bound address", run.Output, StringComparison.Ordinal);
        Assert.Equal(BoundAddressGuard.ExitCode, run.ExitCode);
        Assert.Equal(3, run.ExitCode);
    }

    private static WebApplication BuildInProcess(Action<Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions> listen, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production", ContentRootPath = ApiProjectDir, ApplicationName = typeof(Program).Assembly.GetName().Name });
        builder.Configuration.AddInMemoryCollection(TestJwt.Settings.Select(kv => new KeyValuePair<string, string?>(kv.Key, kv.Value)));
        builder.Configuration.AddInMemoryCollection(settings ?? new Dictionary<string, string?>());
        builder.AddShopFloorApi();
        builder.WebHost.ConfigureKestrel(listen); // code-level binding: invisible to the configuration check
        var app = builder.Build();
        app.UseShopFloorApi();
        return app;
    }

    private static int BoundPort(WebApplication app) =>
        new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().Replace("[::]", "localhost", StringComparison.Ordinal)).Port;

    [Fact]
    public async Task RunTime_CodeLevelListenAnyIP_StopsHost_AndServesNothing()
    {
        await using var app = BuildInProcess(o => o.ListenAnyIP(0));

        await app.StartAsync();
        var guard = app.Services.GetRequiredService<BoundAddressGuard>();
        var port = BoundPort(app);
        var served = false;
        try
        {
            using var client = new HttpClient();
            using var response = await client.GetAsync(new Uri($"http://127.0.0.1:{port}/health/live"));
            served = response.IsSuccessStatusCode;
        }
        catch (HttpRequestException)
        {
            // aborted by the guard or already stopped
        }

        Assert.True(guard.Failed);
        Assert.False(guard.Verified);
        Assert.True(app.Lifetime.ApplicationStopping.IsCancellationRequested);
        Assert.False(served);
        await app.StopAsync();
    }

    [Fact]
    public async Task RunTime_CodeLevelListenAnyIP_WithOptIn_Serves()
    {
        await using var app = BuildInProcess(o => o.ListenAnyIP(0), new Dictionary<string, string?> { ["Api:AllowRemoteAccess"] = "true" });

        await app.StartAsync();
        using var client = new HttpClient();
        using var response = await client.GetAsync(new Uri($"http://127.0.0.1:{BoundPort(app)}/health/live"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False(app.Services.GetRequiredService<BoundAddressGuard>().Failed);
        await app.StopAsync();
    }

    [Fact]
    public async Task RunTime_CodeLevelListenLoopback_Serves()
    {
        await using var app = BuildInProcess(o => o.Listen(IPAddress.Loopback, 0));

        await app.StartAsync();
        using var client = new HttpClient();
        using var response = await client.GetAsync(new Uri($"http://127.0.0.1:{BoundPort(app)}/health/live"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(app.Services.GetRequiredService<BoundAddressGuard>().Verified);
        await app.StopAsync();
    }

    [Theory]
    [InlineData("http://127.0.0.1:5080", 0)]
    [InlineData("http://localhost:5080", 0)]
    [InlineData("http://[::1]:5080", 0)]
    [InlineData("http://[::]:5093", 1)]
    [InlineData("http://0.0.0.0:5093", 1)]
    [InlineData("https://10.0.0.5:443", 1)]
    public void FindBoundProblems(string address, int expected)
        => Assert.Equal(expected, NetworkExposure.FindBoundProblems([address]).Count);

    [Theory]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://0.0.0.0:5093", true)]
    [InlineData("Kestrel:Endpoints:Https:Url", "https://[::]:5094", true)]
    [InlineData("Kestrel:Endpoints:Named:Url", "http://plant-api.example:5095", true)]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://127.0.0.1:5093", false)]
    [InlineData("Kestrel:Endpoints:Http:Url", "http://localhost:5093", false)]
    [InlineData("https_ports", "8443", true)]
    public void ConfigGuard_KestrelEndpoints_AndHttpsPorts(string key, string value, bool refused)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["AllowedHosts"] = "localhost;127.0.0.1;[::1]",
            [key] = value,
        }).Build();

        var ex = Record.Exception(() => NetworkExposure.EnsureLoopbackOnly(configuration));

        Assert.Equal(refused, ex is InvalidOperationException);
    }
}
