using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using ShopFloorQc.Gateway;
using ShopFloorQc.Spc;

namespace ShopFloorQc.Gateway.Tests;

public class SpcMonitorServiceTests
{
    // Deterministic in-control pattern around 25.00 with non-zero moving ranges.
    private static readonly double[] InControl = { 25.02, 24.97, 25.01, 24.99, 25.03, 24.98, 25.00, 25.01, 24.98, 25.02 };

    private static SpcMonitorService Monitor(int baselineSize) =>
        new(new MeasurementChannel(16), Options.Create(new GatewayOptions { SpcBaselineSize = baselineSize }), NullLogger<SpcMonitorService>.Instance);

    private static List<RuleViolation> Feed(SpcMonitorService monitor, IEnumerable<double> values, string device = "dev", string characteristic = "c0")
    {
        var all = new List<RuleViolation>();
        foreach (var v in values)
        {
            all.AddRange(monitor.Process(new Measurement(device, characteristic, RegisterArea.Holding, 0, v, DateTimeOffset.UnixEpoch)));
        }

        return all;
    }

    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public void SmallBaseline_BigOutlier_FiresRule1(int baselineSize)
    {
        var monitor = Monitor(baselineSize);
        var violations = Feed(monitor, InControl.Take(baselineSize).Append(26.0));

        Assert.Equal(new[] { new RuleViolation(WesternElectricRule.Rule1BeyondThreeSigma, baselineSize) }, violations);
    }

    [Fact]
    public void BaselineReadings_AreNotTested_AndLimitsFreezeAfterBaseline()
    {
        var monitor = Monitor(8);
        Assert.Empty(Feed(monitor, InControl.Take(7)));
        Assert.Null(monitor.GetLimits("dev", "c0"));

        Feed(monitor, InControl.Skip(7).Take(1));
        var limits = monitor.GetLimits("dev", "c0");
        Assert.NotNull(limits);
        Assert.Equal(IndividualsChart.Compute(InControl.Take(8).ToArray()), limits);

        Feed(monitor, new[] { 30.0, 30.0, 30.0 });
        Assert.Equal(limits, monitor.GetLimits("dev", "c0")); // frozen: later readings never move the limits
    }

    [Fact]
    public void SustainedShift_IsDetectedOnEveryShiftedPoint_NotMasked()
    {
        var monitor = Monitor(10);
        Feed(monitor, InControl);
        var sigma = monitor.GetLimits("dev", "c0")!.Sigma;

        // 30 consecutive readings shifted by +5 sigma: every one of them must be flagged, including the last.
        var shifted = Enumerable.Range(0, 30).Select(i => 25.0 + (5 * sigma) + (i % 2 == 0 ? 0.001 : -0.001)).ToArray();
        var violations = Feed(monitor, shifted);

        var rule1 = violations.Where(v => v.Rule == WesternElectricRule.Rule1BeyondThreeSigma).Select(v => v.Index).ToArray();
        Assert.Equal(Enumerable.Range(10, 30), rule1);
        Assert.Contains(violations, v => v.Rule == WesternElectricRule.Rule4EightOnOneSide && v.Index == 39);
    }

    [Fact]
    public void SmallSustainedShift_WithinOneSigma_FiresRule4AfterEightPoints()
    {
        var monitor = Monitor(10);
        Feed(monitor, InControl);
        var limits = monitor.GetLimits("dev", "c0")!;

        var violations = Feed(monitor, Enumerable.Repeat(limits.Center + (0.5 * limits.Sigma), 8));

        Assert.Equal(new[] { new RuleViolation(WesternElectricRule.Rule4EightOnOneSide, 17) }, violations);
    }

    [Fact]
    public void ConstantBaseline_DoesNotEstablishZeroSigmaLimits()
    {
        var monitor = Monitor(8);
        Assert.Empty(Feed(monitor, Enumerable.Repeat(25.0, 20)));
        Assert.Null(monitor.GetLimits("dev", "c0"));

        Feed(monitor, new[] { 25.1 }); // first variation in the sliding baseline window
        Assert.True(monitor.GetLimits("dev", "c0")!.Sigma > 0);
    }

    [Fact]
    public void Characteristics_AreTrackedIndependently()
    {
        var monitor = Monitor(8);
        Feed(monitor, InControl.Take(8), "a", "c0");
        Assert.NotNull(monitor.GetLimits("a", "c0"));
        Assert.Null(monitor.GetLimits("a", "c1"));
        Assert.Null(monitor.GetLimits("b", "c0"));
        Assert.Empty(Feed(monitor, new[] { 26.0 }, "b", "c0")); // b is still in its baseline phase
    }
}
