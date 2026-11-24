using ShopFloorQc.Spc;

namespace ShopFloorQc.Spc.Tests;

public class XbarRChartTests
{
    [Fact]
    public void Compute_KnownSubgroups_ProducesTextbookLimits()
    {
        var subgroups = new[]
        {
            new double[] { 1, 2, 3, 4, 5 },
            new double[] { 2, 3, 4, 5, 6 },
            new double[] { 3, 4, 5, 6, 7 },
        };

        var limits = XbarRChart.Compute(subgroups);

        Assert.Equal(5, limits.SubgroupSize);
        Assert.Equal(4.0, limits.GrandMean, 10);
        Assert.Equal(4.0, limits.MeanRange, 10);
        Assert.Equal(4.0 + (0.577 * 4), limits.XbarUcl, 10);
        Assert.Equal(4.0 - (0.577 * 4), limits.XbarLcl, 10);
        Assert.Equal(2.114 * 4, limits.RUcl, 10);
        Assert.Equal(0.0, limits.RLcl, 10);
        Assert.Equal(4.0 / 2.326, limits.SigmaWithin, 10);
        Assert.Equal(new[] { 3.0, 4.0, 5.0 }, limits.SubgroupMeans);
    }

    [Fact]
    public void Compute_UnequalSubgroups_Throws()
    {
        var subgroups = new[] { new double[] { 1, 2, 3 }, new double[] { 1, 2 } };
        Assert.Throws<ArgumentException>(() => XbarRChart.Compute(subgroups));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(11)]
    public void Compute_UnsupportedSubgroupSize_Throws(int n)
    {
        var subgroups = new[] { Enumerable.Range(0, n).Select(i => (double)i).ToArray() };
        Assert.Throws<ArgumentOutOfRangeException>(() => XbarRChart.Compute(subgroups));
    }
}
