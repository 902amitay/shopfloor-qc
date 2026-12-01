// Temporary diagnostic for issue #44 (not merged): measures connect/timer/round-trip behaviour on the CI runner.
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ShopFloorQc.Gateway;
using ShopFloorQc.ModbusSimulator;

Console.WriteLine($"OS={Environment.OSVersion} cpus={Environment.ProcessorCount} framework={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
ThreadPool.GetMinThreads(out var minW, out var minIo);
Console.WriteLine($"threadpool min worker={minW} io={minIo}");

static string Ms(Stopwatch sw) => $"{sw.Elapsed.TotalMilliseconds,8:F1} ms";

Console.WriteLine("== 1. refused loopback connect, no cancellation");
for (var i = 0; i < 5; i++)
{
    var port = SimulatedDevice.GetFreeTcpPort();
    using var tcp = new TcpClient();
    var sw = Stopwatch.StartNew();
    try { await tcp.ConnectAsync(new[] { IPAddress.Loopback }, port, CancellationToken.None); Console.WriteLine($"  connected?! {Ms(sw)}"); }
    catch (Exception ex) { Console.WriteLine($"  {Ms(sw)} {ex.GetType().Name}: {(ex as SocketException)?.SocketErrorCode}"); }
}

Console.WriteLine("== 2. refused loopback connect, CancelAfter(200 ms)");
for (var i = 0; i < 5; i++)
{
    var port = SimulatedDevice.GetFreeTcpPort();
    using var tcp = new TcpClient();
    using var cts = new CancellationTokenSource(200);
    var sw = Stopwatch.StartNew();
    try { await tcp.ConnectAsync(new[] { IPAddress.Loopback }, port, cts.Token); Console.WriteLine($"  connected?! {Ms(sw)}"); }
    catch (Exception ex) { Console.WriteLine($"  {Ms(sw)} {ex.GetType().Name}"); }
}

Console.WriteLine("== 3. FluentModbusRegisterReader to refused port, TimeoutMs=200");
for (var i = 0; i < 5; i++)
{
    var device = new DeviceOptions { Name = "absent", Host = "127.0.0.1", Port = SimulatedDevice.GetFreeTcpPort(), RegisterCount = 1, TimeoutMs = 200 };
    using var reader = new FluentModbusRegisterReader(device);
    var sw = Stopwatch.StartNew();
    try { await reader.ReadRegistersAsync(RegisterArea.Holding, 0, 1, CancellationToken.None); }
    catch (Exception ex) { Console.WriteLine($"  {Ms(sw)} {ex.GetType().Name}"); }
}

Console.WriteLine("== 4. outer token cancelled at 1500 ms while connecting to refused port (DeviceNeverAvailable shape)");
for (var i = 0; i < 3; i++)
{
    var device = new DeviceOptions { Name = "absent", Host = "127.0.0.1", Port = SimulatedDevice.GetFreeTcpPort(), RegisterCount = 1, PollIntervalMs = 20, MaxBackoffMs = 160, TimeoutMs = 200 };
    using var reader = new FluentModbusRegisterReader(device);
    var status = new DeviceStatusTracker(TimeProvider.System).For(device.Name);
    var poller = new DevicePoller(device, reader, new MeasurementChannel(10).Writer, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, status);
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
    var sw = Stopwatch.StartNew();
    await poller.RunAsync(cts.Token);
    Console.WriteLine($"  RunAsync returned after {Ms(sw)}; failures={status.Snapshot().Failures}");
}

Console.WriteLine("== 5. timer granularity: Task.Delay(1) and Task.Delay(20)");
foreach (var d in new[] { 1, 20 })
{
    var samples = new List<double>();
    for (var i = 0; i < 20; i++) { var sw = Stopwatch.StartNew(); await Task.Delay(d); samples.Add(sw.Elapsed.TotalMilliseconds); }
    Console.WriteLine($"  Delay({d}): min {samples.Min():F1} avg {samples.Average():F1} max {samples.Max():F1} ms");
}

async Task RoundTrips(string label, int n)
{
    using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
    var device = new DeviceOptions { Name = "rt", Host = "127.0.0.1", Port = sim.Endpoint.Port, RegisterCount = 2, TimeoutMs = 30_000 };
    using var reader = new FluentModbusRegisterReader(device);
    var lat = new List<double>();
    for (var i = 0; i < n; i++)
    {
        var sw = Stopwatch.StartNew();
        await reader.ReadRegistersAsync(RegisterArea.Holding, 0, 2, CancellationToken.None);
        lat.Add(sw.Elapsed.TotalMilliseconds);
    }
    lat.Sort();
    Console.WriteLine($"  {label}: n={n} first={lat.Count} p50={lat[n / 2]:F2} p99={lat[n * 99 / 100]:F2} max={lat[^1]:F1} ms");
}

Console.WriteLine("== 6. loopback Modbus round trips (in-process simulator)");
await RoundTrips("idle", 2000);

Console.WriteLine("== 7. round trips while the thread pool is saturated by blocking work items");
using (var stop = new CancellationTokenSource())
{
    var blockers = Enumerable.Range(0, Environment.ProcessorCount * 4).Select(_ => Task.Run(() => { while (!stop.IsCancellationRequested) { Thread.Sleep(50); } })).ToArray();
    var sw = Stopwatch.StartNew();
    await RoundTrips("pool-saturated", 200);
    Console.WriteLine($"  (took {Ms(sw)}; threads now {ThreadPool.ThreadCount})");
    stop.Cancel();
    await Task.WhenAll(blockers);
}

// Saturate the pool the way sync-over-async does: work items that block on work queued behind them.
static Task[] SyncOverAsyncBlockers(int count, CancellationToken stop) => Enumerable.Range(0, count).Select(_ => Task.Run(() =>
{
    while (!stop.IsCancellationRequested)
    {
        Task.Run(() => Thread.Sleep(1)).Wait(); // blocks a pool thread until another pool item runs
    }
})).ToArray();

Console.WriteLine("== 8. DeviceNeverAvailable shape with sync-over-async load (2 x cpus blockers)");
for (var i = 0; i < 3; i++)
{
    using var stop = new CancellationTokenSource();
    var blockers = SyncOverAsyncBlockers(Environment.ProcessorCount * 2, stop.Token);
    var device = new DeviceOptions { Name = "absent", Host = "127.0.0.1", Port = SimulatedDevice.GetFreeTcpPort(), RegisterCount = 1, PollIntervalMs = 20, MaxBackoffMs = 160, TimeoutMs = 200 };
    using var reader = new FluentModbusRegisterReader(device);
    var status = new DeviceStatusTracker(TimeProvider.System).For(device.Name);
    var poller = new DevicePoller(device, reader, new MeasurementChannel(10).Writer, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, status);
    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1.5));
    var sw = Stopwatch.StartNew();
    await poller.RunAsync(cts.Token);
    Console.WriteLine($"  RunAsync returned after {Ms(sw)}; failures={status.Snapshot().Failures}");
    stop.Cancel();
    await Task.WhenAll(blockers);
}

Console.WriteLine("== 9. StaleReading shape (120 polls, TimeoutMs=2000) with sync-over-async load");
for (var i = 0; i < 3; i++)
{
    using var stop = new CancellationTokenSource();
    var blockers = SyncOverAsyncBlockers(Environment.ProcessorCount * 2, stop.Token);
    using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
    var device = new DeviceOptions { Name = "gauge-01", Host = "127.0.0.1", Port = sim.Endpoint.Port, RegisterCount = 2, UpdateCounterAddress = 0 };
    using var reader = new FluentModbusRegisterReader(device);
    var poller = new DevicePoller(device, reader, new MeasurementChannel(10_000).Writer, TimeProvider.System, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
    var timeouts = 0; double max = 0;
    var total = Stopwatch.StartNew();
    for (var p = 0; p < 120; p++)
    {
        if (p % 4 == 0) { sim.PublishUpdate(0, 1, new[] { 25.0 + p }); }
        var sw = Stopwatch.StartNew();
        try { await poller.PollOnceAsync(CancellationToken.None); } catch (TimeoutException) { timeouts++; }
        max = Math.Max(max, sw.Elapsed.TotalMilliseconds);
    }
    Console.WriteLine($"  120 polls in {Ms(total)}; slowest {max:F0} ms; timeouts={timeouts}");
    stop.Cancel();
    await Task.WhenAll(blockers);
}
