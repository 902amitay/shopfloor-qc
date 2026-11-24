using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ShopFloorQc.Gateway;
using ShopFloorQc.ModbusSimulator;
using ShopFloorQc.Spc;

namespace ShopFloorQc.Gateway.IntegrationTests;

/// <summary>#6 simulator scenarios: shape of each scenario, and SPC reaction through simulator -> gateway -> monitor.</summary>
public class SimulatorScenarioTests
{
    private const double Nominal = 25.0;
    private const double Sigma = 0.05;

    private static ScenarioGenerator Scenario(ScenarioKind kind, double magnitude = double.NaN, int startAfter = 30, int seed = 5)
        => new(new MeasurementGenerator(Nominal, Sigma, seed), new ScenarioOptions { Kind = kind, StartAfter = startAfter, Magnitude = magnitude, Duration = 5, Period = 20 });

    [Fact]
    public void Scenarios_HaveTheDocumentedShape()
    {
        var drift = Scenario(ScenarioKind.Drift, magnitude: 0.1);
        Assert.Equal(0, drift.MeanOffset(29));
        Assert.Equal(0.1 * Sigma, drift.MeanOffset(30), 12);
        Assert.Equal(1.0 * Sigma, drift.MeanOffset(39), 12);

        var shift = Scenario(ScenarioKind.Shift, magnitude: 3);
        Assert.Equal(0, shift.MeanOffset(29));
        Assert.Equal(3 * Sigma, shift.MeanOffset(30), 12);
        Assert.Equal(3 * Sigma, shift.MeanOffset(500), 12);

        var burst = Scenario(ScenarioKind.NoiseBurst, magnitude: 4);
        Assert.Equal(new[] { 1.0, 4, 4, 4, 4, 4, 1, 1 }, Enumerable.Range(29, 8).Select(burst.SigmaFactor));
        Assert.Equal(4, burst.SigmaFactor(50)); // next burst one period later

        var disconnect = Scenario(ScenarioKind.Disconnect);
        Assert.Equal(new[] { 30, 50, 70 }, Enumerable.Range(0, 80).Where(disconnect.DisconnectBefore));
        Assert.Equal(0, disconnect.MeanOffset(60));
    }

    [Fact]
    public void Steady_IsDeterministicForASeed_AndInControl()
    {
        var a = Scenario(ScenarioKind.Steady);
        var b = Scenario(ScenarioKind.Steady);
        var xs = Enumerable.Range(0, 200).Select(_ => a.Next()).ToArray();

        Assert.Equal(xs, Enumerable.Range(0, 200).Select(_ => b.Next()));
        Assert.InRange(xs.Average(), Nominal - Sigma, Nominal + Sigma);
    }

    [Theory]
    [InlineData("steady", ScenarioKind.Steady)]
    [InlineData("noise-burst", ScenarioKind.NoiseBurst)]
    [InlineData("Drift", ScenarioKind.Drift)]
    public void ParseKind_AcceptsKebabCase(string text, ScenarioKind expected) => Assert.Equal(expected, ScenarioOptions.ParseKind(text));

    [Fact]
    public void InvalidScenario_IsRejected()
    {
        Assert.Throws<ArgumentException>(() => ScenarioOptions.ParseKind("earthquake"));
        Assert.Throws<ArgumentException>(() => new ScenarioOptions { Kind = ScenarioKind.NoiseBurst, Duration = 30, Period = 20 }.Validate());
        Assert.Throws<ArgumentException>(() => new ScenarioOptions { StartAfter = -1 }.Validate());
    }

    /// <summary>Feed <paramref name="samples"/> scenario samples through simulator -> poller -> SPC; return the sample indexes of each rule.</summary>
    private static async Task<List<RuleViolation>> RunThroughGateway(ScenarioGenerator scenario, int samples, int baseline = 25)
    {
        using var sim = SimulatedDevice.StartOnFreeLoopbackPort();
        var device = new DeviceOptions
        {
            Name = "scenario-dev",
            Host = sim.Endpoint.Address.ToString(),
            Port = sim.Endpoint.Port,
            StartAddress = 0,
            RegisterCount = 2,
            UpdateCounterAddress = 0,
            Scale = 1.0 / SimulatedDevice.ScaleFactor,
            // Generous: this test checks SPC detection, not timeouts; CI runners can stall loopback I/O for seconds
            // while other test assemblies run in parallel.
            TimeoutMs = 10_000,
        };
        var channel = new MeasurementChannel(1000);
        using var reader = new FluentModbusRegisterReader(device);
        var poller = new DevicePoller(device, reader, channel.Writer, TimeProvider.System, NullLogger.Instance);
        var monitor = new SpcMonitorService(channel, Options.Create(new GatewayOptions { SpcBaselineSize = baseline }), NullLogger<SpcMonitorService>.Instance);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var violations = new List<RuleViolation>();
        for (var i = 0; i < samples; i++)
        {
            sim.PublishUpdate(0, 1, new[] { scenario.Next() });
            Assert.True(await poller.PollOnceAsync(cts.Token));
            violations.AddRange(monitor.Process(await channel.Reader.ReadAsync(cts.Token)));
        }

        return violations;
    }

    [Fact]
    public async Task Shift_IsDetectedSoonAfterItStarts()
    {
        var violations = await RunThroughGateway(Scenario(ScenarioKind.Shift, magnitude: 4, startAfter: 40), samples: 60);

        Assert.DoesNotContain(violations, v => v.Index < 40 && v.Rule == WesternElectricRule.Rule1BeyondThreeSigma);
        Assert.Contains(violations, v => v.Index is >= 40 and < 45);
    }

    [Fact]
    public async Task Drift_IsDetectedWhileItGrows()
    {
        var violations = await RunThroughGateway(Scenario(ScenarioKind.Drift, magnitude: 0.2, startAfter: 40), samples: 70);

        var first = violations.Where(v => v.Index >= 40).Select(v => v.Index).DefaultIfEmpty(-1).Min();
        Assert.InRange(first, 40, 60); // offset reaches 3 sigma after 15 samples
        Assert.Contains(violations, v => v.Rule == WesternElectricRule.Rule1BeyondThreeSigma && v.Index > 40);
    }

    [Fact]
    public async Task NoiseBurst_FiresRule1InsideTheBurst()
    {
        var violations = await RunThroughGateway(Scenario(ScenarioKind.NoiseBurst, magnitude: 6, startAfter: 40), samples: 65);

        var rule1 = violations.Where(v => v.Rule == WesternElectricRule.Rule1BeyondThreeSigma).Select(v => v.Index).ToList();
        Assert.NotEmpty(rule1);
        Assert.All(rule1, i => Assert.True((i - 40) % 20 < 5, $"rule 1 at sample {i} outside a burst"));
    }
}
