using ShopFloorQc.Spc;

namespace ShopFloorQc.Spc.Tests;

public class WesternElectricRulesTests
{
    private static IReadOnlyList<RuleViolation> Eval(params double[] points) => WesternElectricRules.Evaluate(points, center: 0, sigma: 1);

    [Fact]
    public void InControlSeries_HasNoViolations()
    {
        var points = Enumerable.Range(0, 20).Select(i => i % 2 == 0 ? 0.5 : -0.5).ToArray();
        Assert.Empty(Eval(points));
    }

    [Fact]
    public void Rule1_PointBeyondThreeSigma()
    {
        var v = Eval(0, 0, -3.5);
        Assert.Contains(new RuleViolation(WesternElectricRule.Rule1BeyondThreeSigma, 2), v);
    }

    [Fact]
    public void Rule2_TwoOfThreeBeyondTwoSigmaSameSide()
    {
        var v = Eval(2.5, 0, 2.5);
        Assert.Equal(new[] { new RuleViolation(WesternElectricRule.Rule2TwoOfThreeBeyondTwoSigma, 2) }, v);
    }

    [Fact]
    public void Rule2_OppositeSides_NotFlagged() => Assert.Empty(Eval(2.5, -2.5, 0));

    [Fact]
    public void Rule3_FourOfFiveBeyondOneSigmaSameSide()
    {
        var v = Eval(1.5, 1.5, 0, 1.5, 1.5);
        Assert.Equal(new[] { new RuleViolation(WesternElectricRule.Rule3FourOfFiveBeyondOneSigma, 4) }, v);
    }

    [Fact]
    public void Rule4_EightConsecutiveOnOneSide()
    {
        var v = Eval(Enumerable.Repeat(-0.5, 8).ToArray());
        Assert.Equal(new[] { new RuleViolation(WesternElectricRule.Rule4EightOnOneSide, 7) }, v);
    }

    [Fact]
    public void Rule4_SevenOnOneSide_NotFlagged() => Assert.Empty(Eval(Enumerable.Repeat(0.5, 7).ToArray()));

    [Fact]
    public void InvalidSigma_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => WesternElectricRules.Evaluate(new[] { 1.0 }, 0, 0));
}
