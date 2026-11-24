using System.Globalization;
using System.Net;
using ShopFloorQc.ModbusSimulator;

// Usage: ModbusSimulator [--port 5020] [--registers 4] [--interval-ms 500] [--nominal 25.0] [--sigma 0.05] [--seed 42]
// Register layout: holding register 0 = update counter (incremented after every refresh, modulo 65536),
// holding registers 1..N = measurements (value x ScaleFactor). See docs/STALE-READINGS.md.
// Binds to 127.0.0.1 only. Modbus TCP is unauthenticated; do not expose this simulator on a network.
var options = ParseArgs(args);
var port = (int)options.GetValueOrDefault("port", 5020);
var registers = (int)options.GetValueOrDefault("registers", 4);
var interval = TimeSpan.FromMilliseconds(options.GetValueOrDefault("interval-ms", 500));
var nominal = options.GetValueOrDefault("nominal", 25.0);
var sigma = options.GetValueOrDefault("sigma", 0.05);
var seed = (int)options.GetValueOrDefault("seed", 42);

using var device = new SimulatedDevice(new IPEndPoint(IPAddress.Loopback, port));
var generators = Enumerable.Range(0, registers).Select(i => new MeasurementGenerator(nominal, sigma, seed + i)).ToArray();
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

const int CounterAddress = 0;
const int FirstValueAddress = 1;
var values = new double[registers];
Console.WriteLine($"Modbus simulator listening on {device.Endpoint}: update counter at HR{CounterAddress}, {registers} measurement register(s) at HR{FirstValueAddress}..HR{registers} (scale x{SimulatedDevice.ScaleFactor}), refresh every {interval.TotalMilliseconds} ms. Ctrl+C to stop.");
using var timer = new PeriodicTimer(interval);
try
{
    while (await timer.WaitForNextTickAsync(cts.Token))
    {
        for (var i = 0; i < generators.Length; i++)
        {
            values[i] = generators[i].Next();
        }

        device.PublishUpdate(CounterAddress, FirstValueAddress, values);
    }
}
catch (OperationCanceledException)
{
    // shutting down
}

static Dictionary<string, double> ParseArgs(string[] args)
{
    var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
    for (var i = 0; i + 1 < args.Length; i += 2)
    {
        if (args[i].StartsWith("--", StringComparison.Ordinal))
        {
            result[args[i][2..]] = double.Parse(args[i + 1], CultureInfo.InvariantCulture);
        }
    }

    return result;
}
