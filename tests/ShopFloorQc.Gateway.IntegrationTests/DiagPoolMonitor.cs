// Temporary diagnostic for issue #44 (diag branch only, not merged).
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace ShopFloorQc.Gateway.IntegrationTests;

internal static class DiagPoolMonitor
{
    [ModuleInitializer]
    internal static void Start()
    {
        var path = Environment.GetEnvironmentVariable("DIAG44_POOL_LOG");
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        var t = new Thread(() =>
        {
            var sw = Stopwatch.StartNew();
            using var w = new StreamWriter(path, append: true) { AutoFlush = true };
            w.WriteLine($"# pid={Environment.ProcessId} cpus={Environment.ProcessorCount}");
            double worst = 0;
            while (true)
            {
                var queued = sw.Elapsed.TotalMilliseconds;
                var done = new ManualResetEventSlim();
                double ran = 0;
                ThreadPool.UnsafeQueueUserWorkItem(_ => { ran = sw.Elapsed.TotalMilliseconds; done.Set(); }, null);
                done.Wait();
                var lateness = ran - queued;
                worst = Math.Max(worst, lateness);
                if (lateness > 50)
                {
                    w.WriteLine($"t={queued:F0}ms pool-lateness={lateness:F0}ms threads={ThreadPool.ThreadCount} pending={ThreadPool.PendingWorkItemCount}");
                }

                Thread.Sleep(20);
                var slept = sw.Elapsed.TotalMilliseconds - ran;
                if (slept > 250)
                {
                    w.WriteLine($"t={ran:F0}ms monitor-thread-oversleep={slept:F0}ms (Sleep(20)); process/CPU stall");
                }
            }
        }) { IsBackground = true, Name = "diag44" };
        t.Start();
    }
}
