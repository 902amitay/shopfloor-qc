using ShopFloorQc.ModbusSimulator;

namespace ShopFloorQc.Gateway.IntegrationTests;

public sealed class HangGuardTests
{
    [Fact]
    public void CreateTokenSource_CancelsAfterTheTimeout_OnADedicatedThread()
    {
        using var cts = HangGuard.CreateTokenSource(TimeSpan.FromMilliseconds(200));
        Assert.True(cts.Token.WaitHandle.WaitOne(TimeSpan.FromSeconds(5)));
        Assert.True(cts.IsCancellationRequested);
    }

    [Fact]
    public void CreateTokenSource_DisposeBeforeTimeout_DoesNotThrow()
    {
        var cts = HangGuard.CreateTokenSource(TimeSpan.FromSeconds(30));
        cts.Dispose();
        Thread.Sleep(50);
    }
}

public sealed class SimulatedDeviceGuardTests
{
    [Fact]
    public async Task GoOnline_AfterAwaitedGoOfflineAsync_ListensAgain()
    {
        await using var device = SimulatedDevice.StartOnFreeLoopbackPort();
        await device.GoOfflineAsync();
        Assert.False(device.IsOnline);
        device.GoOnline();
        Assert.True(device.IsOnline);
    }

    [Fact]
    public void GoOnline_WhileAStopIsStillInFlight_Throws()
    {
        using var device = SimulatedDevice.StartOnFreeLoopbackPort();
        device.GoOffline();
        Assert.False(device.IsOnline);
        device.SetStopInFlightForTests();
        var ex = Assert.Throws<InvalidOperationException>(device.GoOnline);
        Assert.Contains("GoOfflineAsync", ex.Message, StringComparison.Ordinal);
        Assert.False(device.IsOnline);
    }
}
