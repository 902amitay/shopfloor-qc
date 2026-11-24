using ShopFloorQc.Spc;

namespace ShopFloorQc.Spc.Tests;

public class StatisticsTests
{
    private static readonly double[] Data = { 2, 4, 4, 4, 5, 5, 7, 9 };

    [Fact]
    public void Mean_IsArithmeticMean() => Assert.Equal(5.0, Statistics.Mean(Data), 10);

    [Fact]
    public void SampleStdDev_UsesNMinusOne() => Assert.Equal(Math.Sqrt(32.0 / 7.0), Statistics.SampleStdDev(Data), 10);

    [Fact]
    public void Range_IsMaxMinusMin() => Assert.Equal(7.0, Statistics.Range(Data), 10);

    [Fact]
    public void Mean_Empty_Throws() => Assert.Throws<ArgumentException>(() => Statistics.Mean(Array.Empty<double>()));

    [Fact]
    public void SampleStdDev_SingleValue_Throws() => Assert.Throws<ArgumentException>(() => Statistics.SampleStdDev(new[] { 1.0 }));
}
