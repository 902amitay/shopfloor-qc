using System.Net;
using System.Text.Json;
using ShopFloorQc.Spc;

namespace ShopFloorQc.Api.Tests;

public class CapabilityEndpointTests
{
    private static Dictionary<string, string> Specs(params (string Device, string Characteristic, string Lsl, string Usl)[] specs)
    {
        var settings = new Dictionary<string, string>();
        for (var i = 0; i < specs.Length; i++)
        {
            settings[$"Capability:Specifications:{i}:Device"] = specs[i].Device;
            settings[$"Capability:Specifications:{i}:Characteristic"] = specs[i].Characteristic;
            settings[$"Capability:Specifications:{i}:Lsl"] = specs[i].Lsl;
            settings[$"Capability:Specifications:{i}:Usl"] = specs[i].Usl;
        }

        return settings;
    }

    private static async Task<JsonElement> GetAsync(HttpClient client, string url, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(expected == response.StatusCode, $"{url}: expected {expected}, got {response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }

    [Fact]
    public async Task Capability_IsEmpty_WhenNoSpecificationLimitsAreConfigured()
    {
        await using var factory = new ApiFactory(await TestData.SeededAsync());
        using var client = factory.CreateClient();

        var json = await GetAsync(client, "/api/v1/capability");

        Assert.Equal(0, json.GetArrayLength());
    }

    [Fact]
    public async Task Capability_ComputesCpAndCpk_FromStoredMeasurements()
    {
        await using var factory = new ApiFactory(
            await TestData.SeededAsync(),
            settings: Specs(("press-01", "bore", "24.8", "25.2"), ("lathe-02", "missing", "9", "11")));
        using var client = factory.CreateClient();

        var json = await GetAsync(client, "/api/v1/capability");

        Assert.Equal(2, json.GetArrayLength());
        var missing = json[0];
        Assert.Equal("lathe-02", missing.GetProperty("device").GetString());
        Assert.Equal(0, missing.GetProperty("sampleCount").GetInt32());
        Assert.Equal("insufficient-data", missing.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, missing.GetProperty("cpk").ValueKind);

        var bore = json[1];
        var values = Enumerable.Range(0, 30).Select(i => TestData.InControl[i % TestData.InControl.Length]).Append(26.0).ToArray();
        var expected = Capability.FromSamples(values, 24.8, 25.2);
        Assert.Equal("press-01", bore.GetProperty("device").GetString());
        Assert.Equal(31, bore.GetProperty("sampleCount").GetInt32());
        Assert.Equal(expected.Mean, bore.GetProperty("mean").GetDouble(), 10);
        Assert.Equal(expected.Sigma, bore.GetProperty("sigma").GetDouble(), 10);
        Assert.Equal(expected.Cp, bore.GetProperty("cp").GetDouble(), 10);
        Assert.Equal(expected.Cpk, bore.GetProperty("cpk").GetDouble(), 10);
        var cpk = expected.Cpk;
        Assert.Equal(cpk >= 1.33 ? "capable" : cpk >= 1.0 ? "marginal" : "incapable", bore.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Capability_UsesOnlyTheMostRecentSampleSizeMeasurements()
    {
        var settings = Specs(("press-01", "bore", "24.8", "25.2"));
        settings["Capability:SampleSize"] = "10";
        await using var factory = new ApiFactory(await TestData.SeededAsync(), settings: settings);
        using var client = factory.CreateClient();

        var json = await GetAsync(client, "/api/v1/capability");

        Assert.Equal(10, json[0].GetProperty("sampleCount").GetInt32());
    }

    [Fact]
    public async Task Capability_RequiresAuthentication()
    {
        await using var factory = new ApiFactory(await TestData.SeededAsync(), clientRole: null);
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/api/v1/capability");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Theory]
    [InlineData("25.2", "24.8")]
    [InlineData("25", "25")]
    public void Validator_RejectsUslNotGreaterThanLsl(string lsl, string usl)
    {
        var options = new CapabilityOptions
        {
            Specifications = [new SpecificationLimitOptions { Device = "press-01", Characteristic = "bore", Lsl = double.Parse(lsl, System.Globalization.CultureInfo.InvariantCulture), Usl = double.Parse(usl, System.Globalization.CultureInfo.InvariantCulture) }],
        };

        Assert.True(new CapabilityOptionsValidator().Validate(null, options).Failed);
    }

    [Fact]
    public void Validator_RejectsDuplicatesAndInvalidNames()
    {
        var duplicate = new CapabilityOptions
        {
            Specifications =
            [
                new SpecificationLimitOptions { Device = "press-01", Characteristic = "bore", Lsl = 1, Usl = 2 },
                new SpecificationLimitOptions { Device = "press-01", Characteristic = "bore", Lsl = 1, Usl = 3 },
            ],
        };
        var badName = new CapabilityOptions
        {
            Specifications = [new SpecificationLimitOptions { Device = "bad name", Characteristic = "bore", Lsl = 1, Usl = 2 }],
        };
        var valid = new CapabilityOptions
        {
            Specifications = [new SpecificationLimitOptions { Device = "press-01", Characteristic = "bore", Lsl = 1, Usl = 2 }],
        };

        var validator = new CapabilityOptionsValidator();
        Assert.True(validator.Validate(null, duplicate).Failed);
        Assert.True(validator.Validate(null, badName).Failed);
        Assert.True(validator.Validate(null, valid).Succeeded);
    }
}
