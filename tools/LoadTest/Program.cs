using System.Data.Common;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ShopFloorQc.Gateway;
using ShopFloorQc.ModbusSimulator;
using ShopFloorQc.Storage;

namespace ShopFloorQc.LoadTest;

internal sealed record RunConfig(int[] Ports, int WarmupSeconds, int Seconds, bool Postgres);

internal static class Program
{
    private static readonly JsonSerializerOptions OutputJson = new() { WriteIndented = true };
    private static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["--child"])
            {
                var config = JsonSerializer.Deserialize<RunConfig>(await Console.In.ReadToEndAsync().ConfigureAwait(false))
                    ?? throw new InvalidOperationException("Missing run configuration.");
                await RunGatewayAsync(config).ConfigureAwait(false);
                return 0;
            }

            var (seconds, warmup, count, postgres) = Parse(args);
            if (postgres)
            {
                ValidatePostgres();
            }

            await RunLoadAsync(seconds, warmup, count, postgres).ConfigureAwait(false);
            return 0;
        }
        catch (Exception)
        {
            // Provider exceptions can contain connection details. Never echo them.
            Console.Error.WriteLine("Load test failed. Check arguments, local ports and the dedicated test database configuration.");
            return 1;
        }
    }

    private static (int Seconds, int Warmup, int Devices, bool Postgres) Parse(string[] args)
    {
        int seconds = 30, warmup = 5, devices = 50;
        bool postgres = false;
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--postgres")
            {
                postgres = true;
                continue;
            }

            if (i + 1 >= args.Length || !int.TryParse(args[++i], out int value))
            {
                throw new ArgumentException("Expected a numeric option.");
            }

            switch (args[i - 1])
            {
                case "--seconds": seconds = value; break;
                case "--warmup": warmup = value; break;
                case "--devices": devices = value; break;
                default: throw new ArgumentException("Unknown option.");
            }
        }

        if (seconds is < 1 or > 3600 || warmup is < 1 or > 300 || devices is < 1 or > 200)
        {
            throw new ArgumentOutOfRangeException(nameof(args));
        }
        return (seconds, warmup, devices, postgres);
    }

    private static string ValidatePostgres()
    {
        var value = Environment.GetEnvironmentVariable("SHOPFLOOR_LOADTEST_POSTGRES")
            ?? throw new InvalidOperationException("Dedicated test connection required.");
        var parsed = new DbConnectionStringBuilder { ConnectionString = value };
        var host = parsed.TryGetValue("Host", out var h) ? h?.ToString() : null;
        var database = parsed.TryGetValue("Database", out var d) ? d?.ToString() : null;
        if (host is not ("localhost" or "127.0.0.1" or "::1") ||
            database is null || !database.StartsWith("shopfloor_loadtest_", StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Only a dedicated loopback test database is supported.");
        }
        return value;
    }

    private static async Task RunLoadAsync(int seconds, int warmup, int count, bool postgres)
    {
        var devices = new List<SimulatedDevice>();
        Process? child = null;
        try
        {
            for (int i = 0; i < count; i++)
            {
                var device = SimulatedDevice.StartOnFreeLoopbackPort();
                devices.Add(device);
                device.PublishUpdate(0, 1, Values(i, 0));
            }

            var config = new RunConfig(devices.Select(d => d.Endpoint.Port).ToArray(), warmup, seconds, postgres);
            string executable = Environment.ProcessPath ?? throw new InvalidOperationException();
            var start = new ProcessStartInfo(executable)
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, CreateNoWindow = true,
                StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
            };
            if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
            }
            start.ArgumentList.Add("--child");
            child = Process.Start(start) ?? throw new InvalidOperationException();
            var output = child.StandardOutput.ReadToEndAsync();
            var errors = child.StandardError.ReadToEndAsync();
            await child.StandardInput.WriteAsync(JsonSerializer.Serialize(config)).ConfigureAwait(false);
            child.StandardInput.Close();
            var exited = child.WaitForExitAsync();
            int tick = 0;
            var clock = Stopwatch.StartNew();
            while (!exited.IsCompleted)
            {
                var delay = Task.Delay(TimeSpan.FromSeconds(1));
                if (await Task.WhenAny(exited, delay).ConfigureAwait(false) == exited) break;
                tick++;
                for (int i = 0; i < devices.Count; i++) devices[i].PublishUpdate(0, 1, Values(i, tick));
            }
            await exited.ConfigureAwait(false);
            string result = await output.ConfigureAwait(false);
            _ = await errors.ConfigureAwait(false);
            if (child.ExitCode != 0) throw new InvalidOperationException("Gateway failed.");
            using var document = JsonDocument.Parse(result);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                devices = count, registersPerDevice = 10, updateHz = 1, warmupSeconds = warmup,
                measuredSeconds = seconds, provider = postgres ? "Postgres" : "None",
                driverElapsedSeconds = clock.Elapsed.TotalSeconds, gateway = document.RootElement
            }, OutputJson));
        }
        finally
        {
            if (child is not null)
            {
                if (!child.HasExited) { child.Kill(entireProcessTree: true); await child.WaitForExitAsync().ConfigureAwait(false); }
                child.Dispose();
            }
            foreach (var device in devices) await device.DisposeAsync().ConfigureAwait(false);
        }
    }

    private static double[] Values(int device, int tick) =>
        Enumerable.Range(0, 10).Select(i => 10.0 + i + device * 0.01 + (tick % 7) * 0.02).ToArray();

    private static async Task RunGatewayAsync(RunConfig config)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Logging.ClearProviders();
        builder.Services.AddLogging();
        var values = new Dictionary<string, string?>
        {
            ["Storage:Provider"] = config.Postgres ? "Postgres" : "None",
            ["Gateway:ChannelCapacity"] = "10000"
        };
        for (int i = 0; i < config.Ports.Length; i++)
        {
            string prefix = $"Gateway:Devices:{i}:";
            values[prefix + "Name"] = $"sim-{i:D3}";
            values[prefix + "Host"] = "127.0.0.1";
            values[prefix + "Port"] = config.Ports[i].ToString(System.Globalization.CultureInfo.InvariantCulture);
            values[prefix + "StartAddress"] = "1";
            values[prefix + "RegisterCount"] = "10";
            values[prefix + "PollIntervalMs"] = "1000";
        }
        if (config.Postgres)
        {
            values["ConnectionStrings:ShopFloorQc"] = ValidatePostgres();
            values["Storage:MigrateOnStartup"] = "true";
        }
        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddShopFloorGateway(builder.Configuration);
        var latency = new WriteLatency();
        if (config.Postgres)
        {
            var descriptor = builder.Services.Single(d => d.ServiceType == typeof(IQcStore));
            builder.Services.Remove(descriptor);
            builder.Services.AddSingleton<IQcStore>(sp => new TimedStore(
                (IQcStore)ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!), latency));
        }
        using var host = builder.Build();
        await host.StartAsync().ConfigureAwait(false);
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(config.WarmupSeconds)).ConfigureAwait(false);
            var tracker = host.Services.GetRequiredService<DeviceStatusTracker>();
            var before = tracker.Snapshot().ToDictionary(s => s.Device, StringComparer.Ordinal);
            using var metrics = new GatewayMetrics();
            latency.Reset();
            var timer = Stopwatch.StartNew();
            while (timer.Elapsed < TimeSpan.FromSeconds(config.Seconds))
            {
                metrics.Sample();
                await Task.Delay(TimeSpan.FromMilliseconds(250)).ConfigureAwait(false);
            }
            metrics.Sample();
            var after = tracker.Snapshot();
            var channel = host.Services.GetRequiredService<MeasurementChannel>();
            var buffer = host.Services.GetService<PersistenceBuffer>();
            var result = new
            {
                metrics = metrics.Snapshot(),
                elapsedSeconds = timer.Elapsed.TotalSeconds,
                polls = after.Sum(s => s.Polls - (before.TryGetValue(s.Device, out var b) ? b.Polls : 0)),
                failures = after.Sum(s => s.Failures - (before.TryGetValue(s.Device, out var b) ? b.Failures : 0)),
                connected = after.Count(s => s.State == DeviceConnectionState.Connected),
                channelDroppedSinceStart = channel.DroppedCount,
                persistenceDroppedSinceStart = buffer?.DroppedCount,
                persistenceWriteLatency = config.Postgres ? latency.Snapshot() : null
            };
            Console.WriteLine(JsonSerializer.Serialize(result));
        }
        finally
        {
            await host.StopAsync().ConfigureAwait(false);
        }
    }
}
