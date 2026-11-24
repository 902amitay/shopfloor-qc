using ShopFloorQc.Spc;

namespace ShopFloorQc.Spc.Tests;

public class CapabilityTests
{
    [Fact]
    public void Compute_OffCenterProcess_CpkLowerThanCp()
    {
        var result = Capability.Compute(mean: 10, sigma: 1, lsl: 7, usl: 16);
        Assert.Equal(1.5, result.Cp, 10);
        Assert.Equal(1.0, result.Cpk, 10);
    }

    [Fact]
    public void Compute_CenteredProcess_CpEqualsCpk()
    {
        var result = Capability.Compute(mean: 0, sigma: 0.5, lsl: -2, usl: 2);
        Assert.Equal(result.Cp, result.Cpk, 10);
        Assert.Equal(4.0 / 3.0, result.Cp, 10);
    }

    [Fact]
    public void FromSamples_UsesSampleMeanAndStdDev()
    {
        var values = new double[] { 2, 4, 4, 4, 5, 5, 7, 9 };
        var sigma = Math.Sqrt(32.0 / 7.0);
        var result = Capability.FromSamples(values, lsl: 0, usl: 12);
        Assert.Equal(12 / (6 * sigma), result.Cp, 10);
        Assert.Equal(5 / (3 * sigma), result.Cpk, 10);
    }

    [Fact]
    public void Compute_InvalidSpec_Throws() => Assert.Throws<ArgumentException>(() => Capability.Compute(0, 1, 5, 5));

    [Fact]
    public void Compute_ZeroSigma_Throws() => Assert.Throws<ArgumentOutOfRangeException>(() => Capability.Compute(0, 0, -1, 1));
}
