using System.Globalization;
using System.Net;
using ShopFloorQc.ModbusSimulator;

// Usage: ModbusSimulator [--port 5020] [--registers 4] [--interval-ms 500] [--nominal 25.0] [--sigma 0.05] [--seed 42]
//                        [--scenario steady|drift|shift|noise-burst|disconnect] [--start-after 50] [--magnitude M]
//                        [--duration 10] [--period 50] [--disconnect-ms 3000] [--bind 127.0.0.1]
// Register layout: holding register 0 = update counter (incremented after every refresh, modulo 65536),
// holding registers 1..N = measurements (value x ScaleFactor). See docs/STALE-READINGS.md and docs/SIMULATOR.md.
// Binds to 127.0.0.1 by default. Modbus TCP is unauthenticated: use --bind 0.0.0.0 only inside an isolated container
// network (docker compose "plant" network, internal and not published), never on a real network.
var options = ParseArgs(args);
var port = (int)Number(options, "port", 5020);
var registers = (int)Number(options, "registers", 4);
var interval = TimeSpan.FromMilliseconds(Number(options, "interval-ms", 500));
var nominal = Number(options, "nominal", 25.0);
var sigma = Number(options, "sigma", 0.05);
var seed = (int)Number(options, "seed", 42);
var scenario = new ScenarioOptions
{
    Kind = options.TryGetValue("scenario", out var kind) ? ScenarioOptions.ParseKind(kind) : ScenarioKind.Steady,
    StartAfter = (int)Number(options, "start-after", 50),
    Magnitude = Number(options, "magnitude", double.NaN),
    Duration = (int)Number(options, "duration", 10),
    Period = (int)Number(options, "period", 50),
    DisconnectMs = (int)Number(options, "disconnect-ms", 3000),
};

var bind = options.TryGetValue("bind", out var bindText) ? IPAddress.Parse(bindText) : IPAddress.Loopback;
if (!IPAddress.IsLoopback(bind))
{
    Console.WriteLine($"WARNING: listening on {bind}, not loopback. Modbus TCP has no authentication; use only on an isolated network.");
}

await using var device = new SimulatedDevice(new IPEndPoint(bind, port));
var generators = Enumerable.Range(0, registers)
    .Select(i => new ScenarioGenerator(new MeasurementGenerator(nominal, sigma, seed + i), scenario))
    .ToArray();
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

const int CounterAddress = 0;
const int FirstValueAddress = 1;
var values = new double[registers];
Console.WriteLine($"Modbus simulator listening on {device.Endpoint}: update counter at HR{CounterAddress}, {registers} measurement register(s) at HR{FirstValueAddress}..HR{registers} (scale x{SimulatedDevice.ScaleFactor}), refresh every {interval.TotalMilliseconds} ms, scenario {scenario.Kind}. Ctrl+C to stop.");
using var timer = new PeriodicTimer(interval);
try
{
    var sample = 0;
    while (await timer.WaitForNextTickAsync(cts.Token))
    {
        if (generators.Length > 0 && generators[0].DisconnectBefore(sample))
        {
            Console.WriteLine($"Sample {sample}: going offline for {scenario.DisconnectMs} ms");
            await device.GoOfflineAsync();
            await Task.Delay(scenario.DisconnectMs, cts.Token);
            device.GoOnline();
        }

        for (var i = 0; i < generators.Length; i++)
        {
            values[i] = generators[i].Next();
        }

        device.PublishUpdate(CounterAddress, FirstValueAddress, values);
        sample++;
    }
}
catch (OperationCanceledException)
{
    // shutting down
}

static double Number(Dictionary<string, string> options, string key, double fallback)
    => options.TryGetValue(key, out var text) ? double.Parse(text, CultureInfo.InvariantCulture) : fallback;

static Dictionary<string, string> ParseArgs(string[] args)
{
    var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i + 1 < args.Length; i += 2)
    {
        if (args[i].StartsWith("--", StringComparison.Ordinal))
        {
            result[args[i][2..]] = args[i + 1];
        }
    }

    return result;
}
