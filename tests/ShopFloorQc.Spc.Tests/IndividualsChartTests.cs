using ShopFloorQc.Spc;

namespace ShopFloorQc.Spc.Tests;

public class IndividualsChartTests
{
    [Fact]
    public void Compute_UsesMeanMovingRangeOverD2()
    {
        var limits = IndividualsChart.Compute(new double[] { 1, 3, 2, 4, 3 });

        Assert.Equal(2.6, limits.Center, 10);
        Assert.Equal(1.5, limits.MeanMovingRange, 10);
        Assert.Equal(1.5 / 1.128, limits.Sigma, 10);
        Assert.Equal(2.6 + (3 * 1.5 / 1.128), limits.Ucl, 10);
        Assert.Equal(2.6 - (3 * 1.5 / 1.128), limits.Lcl, 10);
        Assert.Equal(3.267 * 1.5, limits.MrUcl, 10);
    }

    [Fact]
    public void Compute_ConstantBaseline_HasZeroSigma() => Assert.Equal(0.0, IndividualsChart.Compute(new double[] { 5, 5, 5 }).Sigma);

    [Fact]
    public void Compute_SingleValue_Throws() => Assert.Throws<ArgumentException>(() => IndividualsChart.Compute(new double[] { 1 }));

    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public void WindowSigmaIncludingTestedPoint_CanNeverReachThreeSigma(int n)
    {
        // Documents the defect fixed in SpcMonitorService: with sigma taken from a window that contains
        // the tested point, an arbitrarily large outlier scores exactly (n - 1) / sqrt(n) < 3 for n <= 10.
        var window = Enumerable.Repeat(0.0, n - 1).Append(1e6).ToArray();
        var z = (window[^1] - Statistics.Mean(window)) / Statistics.SampleStdDev(window);
        Assert.Equal((n - 1) / Math.Sqrt(n), z, 6);
        Assert.True(z < 3);
    }
}
