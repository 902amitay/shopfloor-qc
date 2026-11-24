using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ShopFloorQc.Gateway;

namespace ShopFloorQc.Gateway.Tests;

public class GatewayOptionsValidatorTests
{
    private static GatewayOptions Valid()
    {
        var o = new GatewayOptions();
        o.Devices.Add(new DeviceOptions { Name = "press-01", Host = "127.0.0.1", Port = 502 });
        return o;
    }

    [Fact]
    public void ValidOptions_Pass() => Assert.True(new GatewayOptionsValidator().Validate(null, Valid()).Succeeded);

    [Fact]
    public void NestedDeviceRange_IsValidated()
    {
        var o = Valid();
        o.Devices[0].Port = 70000;
        o.Devices[0].RegisterCount = 0;
        var result = new GatewayOptionsValidator().Validate(null, o);
        Assert.True(result.Failed);
        Assert.Contains(result.Failures!, f => f.Contains("Gateway:Devices:0", StringComparison.Ordinal) && f.Contains("Port", StringComparison.Ordinal));
        Assert.Contains(result.Failures!, f => f.Contains("RegisterCount", StringComparison.Ordinal));
    }

    [Fact]
    public void DuplicateNames_AndEmptyDeviceList_Fail()
    {
        var o = Valid();
        o.Devices.Add(new DeviceOptions { Name = "PRESS-01" });
        Assert.Contains(new GatewayOptionsValidator().Validate(null, o).Failures!, f => f.Contains("duplicate", StringComparison.Ordinal));
        Assert.True(new GatewayOptionsValidator().Validate(null, new GatewayOptions()).Failed);
    }

    [Fact]
    public void RootRange_IsValidated()
    {
        var o = Valid();
        o.SpcBaselineSize = 2;
        Assert.Contains(new GatewayOptionsValidator().Validate(null, o).Failures!, f => f.Contains("SpcBaselineSize", StringComparison.Ordinal));
    }

    [Fact]
    public void Registration_RejectsInvalidNestedConfiguration()
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Gateway:Devices:0:Name"] = "press-01",
            ["Gateway:Devices:0:Port"] = "0",
        }).Build();
        using var provider = new ServiceCollection().AddLogging().AddShopFloorGateway(config).BuildServiceProvider();

        var ex = Assert.Throws<OptionsValidationException>(() => provider.GetRequiredService<IOptions<GatewayOptions>>().Value);
        Assert.Contains(ex.Failures, f => f.Contains("Port", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("press 01")]
    [InlineData("../etc")]
    [InlineData("-x")]
    [InlineData("press-01\n")]
    public void DeviceAndCharacteristicNames_MustBeRouteSafe(string name)
    {
        var o = Valid();
        o.Devices[0].Name = name;
        o.Devices[0].Registers.Add(new RegisterMapOptions { Characteristic = name });

        var failures = new GatewayOptionsValidator().Validate(null, o).Failures!;

        Assert.Contains(failures, f => f.Contains("Gateway:Devices:0: Name must be 1-100 characters", StringComparison.Ordinal));
        Assert.Contains(failures, f => f.Contains("Registers:0: Characteristic must be 1-100 characters", StringComparison.Ordinal));
    }
}
