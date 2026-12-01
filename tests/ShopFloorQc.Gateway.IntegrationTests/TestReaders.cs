using Microsoft.Extensions.Time.Testing;
using ShopFloorQc.Gateway;

namespace ShopFloorQc.Gateway.IntegrationTests;

/// <summary>Readers for simulator tests (issue #44).</summary>
internal static class TestReaders
{
    /// <summary>
    /// A real Modbus TCP reader whose per-request timeout runs on a clock that never advances. For tests about polling
    /// logic (decoding, de-duplication, SPC) against the in-process simulator: a slow or starved test runner must not
    /// turn into a read timeout there. Each test still has an overall real-time deadline (its cancellation token), so a
    /// genuine hang fails the test. The timeout itself is covered by Reader_Timeout_IsMeasuredOnItsTimeProvider.
    /// </summary>
    public static FluentModbusRegisterReader WithoutWallClockTimeout(DeviceOptions device) => new(device, new FakeTimeProvider());
}

/// <summary>Overall real-time limits for the simulator tests.</summary>
internal static class HangGuard
{
    /// <summary>
    /// Per-test real-time deadline. It only turns a genuine hang into a failure; no test compares elapsed real time
    /// against it. It is generous because it is measured on the wall clock of a shared machine, where the whole test
    /// process can be paused for tens of seconds (observed in the issue #44 stress runs on a loaded VM).
    /// </summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// A cancellation token source that cancels after <see cref="Timeout"/>. The timer runs on a dedicated thread:
    /// <see cref="CancellationTokenSource(TimeSpan)"/> uses the thread-pool timer queue, which does not fire when the
    /// pool is starved (issue #44).
    /// </summary>
    public static CancellationTokenSource CreateTokenSource() => CreateTokenSource(Timeout);

    /// <summary>A cancellation token source that cancels after <paramref name="timeout"/> on a dedicated thread.</summary>
    public static CancellationTokenSource CreateTokenSource(TimeSpan timeout)
    {
        var cts = new CancellationTokenSource();
        var thread = new Thread(() =>
        {
            try
            {
                if (!cts.Token.WaitHandle.WaitOne(timeout) && !cts.IsCancellationRequested)
                {
                    cts.Cancel();
                }
            }
            catch (ObjectDisposedException)
            {
            }
        })
        {
            IsBackground = true,
            Name = "HangGuard",
        };
        thread.Start();
        return cts;
    }
}
