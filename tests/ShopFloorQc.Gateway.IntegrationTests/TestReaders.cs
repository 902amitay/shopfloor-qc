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
