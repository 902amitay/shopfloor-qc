using ShopFloorQc.Gateway;

namespace ShopFloorQc.Gateway.Tests;

public class RegisterMapTests
{
    private static RegisterMapOptions Map(string name, int address, RegisterDataType type = RegisterDataType.Int16, RegisterArea area = RegisterArea.Holding, double scale = 1, double offset = 0)
        => new() { Characteristic = name, Address = address, DataType = type, Area = area, Scale = scale, Offset = offset };

    private static DeviceOptions Device(params RegisterMapOptions[] maps)
    {
        var d = new DeviceOptions { Name = "dev" };
        foreach (var m in maps)
        {
            d.Registers.Add(m);
        }

        return d;
    }

    [Theory]
    [InlineData(RegisterDataType.Int16, 0xFF38, -200.0)]
    [InlineData(RegisterDataType.UInt16, 0xFF38, 65336.0)]
    [InlineData(RegisterDataType.Int16, 0x04D2, 1234.0)]
    public void Decode_SingleRegister(RegisterDataType type, int word, double expected)
        => Assert.Equal(expected, RegisterDecoder.Decode(new[] { (ushort)word }, Map("x", 0, type), WordOrder.HighWordFirst));

    [Fact]
    public void Decode_Float32_BothWordOrders()
    {
        var bits = BitConverter.SingleToInt32Bits(25.125f);
        var high = (ushort)(bits >> 16);
        var low = (ushort)bits;
        var map = Map("f", 0, RegisterDataType.Float32);

        Assert.Equal(25.125, RegisterDecoder.Decode(new[] { high, low }, map, WordOrder.HighWordFirst));
        Assert.Equal(25.125, RegisterDecoder.Decode(new[] { low, high }, map, WordOrder.LowWordFirst));
    }

    [Fact]
    public void Decode_AppliesScaleAndOffset()
        => Assert.Equal(12.0, RegisterDecoder.Decode(new ushort[] { 250 }, Map("t", 0, scale: 0.1, offset: -13), WordOrder.HighWordFirst), 9);

    [Fact]
    public void Decode_WrongWidth_Throws()
        => Assert.Throws<ArgumentException>(() => RegisterDecoder.Decode(new ushort[] { 1 }, Map("f", 0, RegisterDataType.Float32), WordOrder.HighWordFirst));

    [Fact]
    public void Plan_LegacyBlock_IsOneHoldingRead_WithHrNames()
    {
        var plan = ReadPlan.Build(new DeviceOptions { Name = "d", StartAddress = 10, RegisterCount = 3, Scale = 0.01 });

        Assert.Equal(new[] { new ReadBlock(RegisterArea.Holding, 10, 3) }, plan.Blocks);
        Assert.Equal(new[] { "HR10", "HR11", "HR12" }, plan.Registers.Select(r => r.Characteristic));
        Assert.All(plan.Registers, r => Assert.Equal(0.01, r.Scale));
    }

    [Fact]
    public void Plan_MergesAdjacentSameArea_SplitsAreasAndGaps()
    {
        var plan = ReadPlan.Build(Device(
            Map("a", 0),
            Map("b", 1, RegisterDataType.Float32), // occupies 1..2
            Map("c", 3),
            Map("gap", 10),
            Map("in", 0, area: RegisterArea.Input),
            Map("in2", 1, RegisterDataType.UInt16, RegisterArea.Input)));

        Assert.Equal(
            new[] { new ReadBlock(RegisterArea.Holding, 0, 4), new ReadBlock(RegisterArea.Holding, 10, 1), new ReadBlock(RegisterArea.Input, 0, 2) },
            plan.Blocks);
        Assert.Equal(new[] { (0, 0), (0, 1), (0, 3), (1, 0), (2, 0), (2, 1) }, plan.Locations);
        Assert.Null(plan.Counter);
    }

    [Fact]
    public void Plan_SplitsAtModbusLimitOf125Registers()
    {
        var maps = Enumerable.Range(0, 130).Select(i => Map($"r{i}", i)).ToArray();
        var plan = ReadPlan.Build(Device(maps));

        Assert.Equal(new[] { new ReadBlock(RegisterArea.Holding, 0, 125), new ReadBlock(RegisterArea.Holding, 125, 5) }, plan.Blocks);
    }

    [Fact]
    public void Plan_CounterBlockIsReadFirst()
    {
        var device = Device(Map("hr", 0), Map("ir", 5, area: RegisterArea.Input));
        device.UpdateCounterArea = RegisterArea.Input;
        device.UpdateCounterAddress = 4;

        var plan = ReadPlan.Build(device);

        Assert.Equal(new[] { new ReadBlock(RegisterArea.Input, 4, 2), new ReadBlock(RegisterArea.Holding, 0, 1) }, plan.Blocks);
        Assert.Equal((0, 0), plan.Counter);
        Assert.Equal(new[] { (1, 0), (0, 1) }, plan.Locations);
    }

    [Fact]
    public void Validator_AcceptsValidMap()
    {
        var options = new GatewayOptions();
        options.Devices.Add(Device(Map("a", 0), Map("b", 1, RegisterDataType.Float32), Map("c", 0, area: RegisterArea.Input)));

        Assert.True(new GatewayOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public void Validator_RejectsDuplicatesOverlapsAndBadValues()
    {
        var device = Device(
            Map("a", 0),
            Map("A", 5),
            Map("f", 1, RegisterDataType.Float32),
            Map("overlaps-f", 2),
            Map("end", 65535, RegisterDataType.Float32),
            Map("zero", 20, scale: 0),
            Map(" ", 30));
        device.UpdateCounterAddress = 0;
        var options = new GatewayOptions();
        options.Devices.Add(device);

        var failures = new GatewayOptionsValidator().Validate(null, options).Failures!.ToList();

        Assert.Contains(failures, f => f.Contains("duplicate characteristic 'a'", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(failures, f => f.Contains("register 2 is used by both 'f' and 'overlaps-f'", StringComparison.Ordinal));
        Assert.Contains(failures, f => f.Contains("used by both 'a' and 'update counter'", StringComparison.Ordinal));
        Assert.Contains(failures, f => f.Contains("runs past address 65535", StringComparison.Ordinal));
        Assert.Contains(failures, f => f.Contains("Registers:5: Scale must be finite and non-zero", StringComparison.Ordinal));
        Assert.Contains(failures, f => f.Contains("Registers:6: Characteristic must not be blank", StringComparison.Ordinal));
    }
}
