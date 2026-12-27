using Microsoft.Extensions.Logging.Abstractions;
using ShopFloorQc.Gateway;
using ShopFloorQc.ModbusSimulator;

namespace ShopFloorQc.Gateway.IntegrationTests;

/// <summary>#2 register maps and #3 input registers (FC04) over real loopback Modbus TCP.</summary>
public class RegisterMapSimulatorTests
{
    [Fact]
    public async Task Plausibility_DropsOnlyOutOfRangeEngineeringValues_AndRecovers()
    {
        await using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
        var device = Device(sim);
        device.Registers.Add(new RegisterMapOptions
        {
            Characteristic = "temperature", Area = RegisterArea.Input, Address = 0,
            Scale = 0.1, Offset = 1, Min = 1, Max = 10,
        });
        device.Registers.Add(Map("unbounded", RegisterArea.Input, 1, RegisterDataType.Int16));
        sim.SetRaw(SimulatedArea.Input, 0, 100); // 11 degrees, outside bounds
        sim.SetRaw(SimulatedArea.Input, 1, 100);
        var channel = new MeasurementChannel(100);
        using var reader = TestReaders.WithoutWallClockTimeout(device);
        var poller = new DevicePoller(device, reader, channel.Writer, TimeProvider.System, NullLogger.Instance);
        using var cts = HangGuard.CreateTokenSource();
        Assert.True(await poller.PollOnceAsync(cts.Token));
        Assert.True(channel.Reader.TryRead(out var unbounded));
        Assert.Equal("unbounded", unbounded.Characteristic);
        Assert.False(channel.Reader.TryRead(out _));
        Assert.Equal(1, poller.ImplausibleValues);

        sim.SetRaw(SimulatedArea.Input, 0, 90); // inclusive upper boundary
        Assert.True(await poller.PollOnceAsync(cts.Token));
        Assert.True(channel.Reader.TryRead(out var temperature));
        Assert.Equal("temperature", temperature.Characteristic);
        Assert.Equal(10, temperature.Value, 8);
        Assert.True(channel.Reader.TryRead(out _));
        Assert.Equal(1, poller.ImplausibleValues);
    }

    private static RegisterMapOptions Map(string name, RegisterArea area, int address, RegisterDataType type, double scale = 1, double offset = 0)
        => new() { Characteristic = name, Area = area, Address = address, DataType = type, Scale = scale, Offset = offset };

    private static async Task<Dictionary<string, Measurement>> PollOnce(DeviceOptions device)
    {
        var channel = new MeasurementChannel(100);
        using var reader = TestReaders.WithoutWallClockTimeout(device);
        var poller = new DevicePoller(device, reader, channel.Writer, TimeProvider.System, NullLogger.Instance);
        using var cts = HangGuard.CreateTokenSource();
        Assert.True(await poller.PollOnceAsync(cts.Token));

        var result = new Dictionary<string, Measurement>();
        while (channel.Reader.TryRead(out var m))
        {
            result.Add(m.Characteristic, m);
        }

        return result;
    }

    private static DeviceOptions Device(SimulatedDevice sim, WordOrder order = WordOrder.HighWordFirst) => new()
    {
        Name = "cmm-01",
        Host = sim.Endpoint.Address.ToString(),
        Port = sim.Endpoint.Port,
        WordOrder = order,
    };

    [Fact]
    public async Task MixedMap_HoldingAndInput_AllDataTypes_DecodedAndNamed()
    {
        await using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
        sim.SetRaw(SimulatedArea.Holding, 0, -1234);                  // int16
        sim.SetRaw(SimulatedArea.Holding, 1, unchecked((short)60000)); // uint16
        sim.SetFloat32(SimulatedArea.Holding, 2, 12.5f);              // float32 at 2..3
        sim.SetRaw(SimulatedArea.Input, 10, 2500);                    // FC04 int16, scaled
        sim.SetFloat32(SimulatedArea.Input, 20, -0.75f);              // FC04 float32
        sim.SetRaw(SimulatedArea.Holding, 10, 9999);                  // same address, other table: must not be confused

        var device = Device(sim);
        device.Registers.Add(Map("offset-um", RegisterArea.Holding, 0, RegisterDataType.Int16, scale: 0.1));
        device.Registers.Add(Map("spindle-rpm", RegisterArea.Holding, 1, RegisterDataType.UInt16));
        device.Registers.Add(Map("bore-mm", RegisterArea.Holding, 2, RegisterDataType.Float32));
        device.Registers.Add(Map("temp-c", RegisterArea.Input, 10, RegisterDataType.Int16, scale: 0.01, offset: 1));
        device.Registers.Add(Map("runout-mm", RegisterArea.Input, 20, RegisterDataType.Float32));

        var values = await PollOnce(device);

        Assert.Equal(-123.4, values["offset-um"].Value, 9);
        Assert.Equal(60000, values["spindle-rpm"].Value);
        Assert.Equal(12.5, values["bore-mm"].Value);
        Assert.Equal(26.0, values["temp-c"].Value, 9);
        Assert.Equal(-0.75, values["runout-mm"].Value);
        Assert.Equal(RegisterArea.Input, values["temp-c"].Area);
        Assert.Equal(10, values["temp-c"].Address);
        Assert.All(values.Values, m => Assert.Equal("cmm-01", m.Device));
    }

    [Fact]
    public async Task Float32_WordSwappedDevice_DecodedWithLowWordFirst()
    {
        await using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
        sim.SetFloat32(SimulatedArea.Holding, 0, 3.14159f, highWordFirst: false);
        var device = Device(sim, WordOrder.LowWordFirst);
        device.Registers.Add(Map("pi", RegisterArea.Holding, 0, RegisterDataType.Float32));

        var values = await PollOnce(device);

        Assert.Equal(3.14159f, (float)values["pi"].Value);
    }

    [Fact]
    public async Task InputRegisterUpdateCounter_SkipsStalePolls()
    {
        await using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
        var device = Device(sim);
        device.Registers.Add(Map("v", RegisterArea.Input, 1, RegisterDataType.Int16));
        device.UpdateCounterArea = RegisterArea.Input;
        device.UpdateCounterAddress = 0;
        var channel = new MeasurementChannel(100);
        using var reader = TestReaders.WithoutWallClockTimeout(device);
        var poller = new DevicePoller(device, reader, channel.Writer, TimeProvider.System, NullLogger.Instance);
        using var cts = HangGuard.CreateTokenSource();

        Assert.Single(poller.Plan.Blocks); // counter and value in one FC04 request
        sim.SetRaw(SimulatedArea.Input, 1, 5);
        sim.SetRaw(SimulatedArea.Input, 0, 1);
        Assert.True(await poller.PollOnceAsync(cts.Token));
        Assert.False(await poller.PollOnceAsync(cts.Token));
        sim.SetRaw(SimulatedArea.Input, 1, 6);
        sim.SetRaw(SimulatedArea.Input, 0, 2);
        Assert.True(await poller.PollOnceAsync(cts.Token));
    }
}
