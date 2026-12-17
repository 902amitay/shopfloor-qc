namespace ShopFloorQc.Spc.Tests;

public class PublishedReferenceTests
{
    [Fact]
    public void XbarR_MatchesOregonStateVariablesControlChartsExample()
    {
        // Leavengood and Reeb, Variables Control Charts (OSU Extension EM 9109), Tables 4 and 6.
        // https://extension.oregonstate.edu/sites/extd8/files/documents/em9109.pdf#page=13
        // Fictional groups reproduce the published summaries: n = 5, grand mean 6.56, mean range 2.50.
        // Each group is symmetric about its center and has a separately chosen range.
        (double Center, double Range)[] groups = [(6.06, 1.5), (6.42, 2.0), (6.74, 3.0), (7.02, 3.5)];
        IReadOnlyList<double>[] readings = groups.Select(group => (IReadOnlyList<double>)new[]
        {
            group.Center - group.Range / 2,
            group.Center - group.Range / 4,
            group.Center,
            group.Center + group.Range / 4,
            group.Center + group.Range / 2,
        }).ToArray();

        var limits = XbarRChart.Compute(readings);

        // The expected limits use OSU's printed factors (0.577, 0, 2.114); allow floating-point rounding.
        // NIST §6.3.2.1 prints 2.115 for n = 5, which would put the R upper limit 0.0025 higher.
        const double tolerance = 1e-10;
        Assert.Equal(5, limits.SubgroupSize);
        Assert.Equal(6.56, limits.GrandMean, tolerance);
        Assert.Equal(2.50, limits.MeanRange, tolerance);
        Assert.Equal(5.1175, limits.XbarLcl, tolerance);
        Assert.Equal(8.0025, limits.XbarUcl, tolerance);
        Assert.Equal(0.0, limits.RLcl, tolerance);
        Assert.Equal(5.285, limits.RUcl, tolerance);
    }

    [Fact]
    public void Individuals_MatchesNistIndividualsControlChartsExample()
    {
        // NIST/SEMATECH e-Handbook, §6.3.2.2, Individuals Control Charts, worked example.
        // https://www.itl.nist.gov/div898/handbook/pmc/section3/pmc322.htm
        // The symmetric offsets have mean zero and their nine absolute differences sum to 15.
        // Scaling them makes the average moving range 16.9/9, which rounds to 1.8778.
        double[] offsets = [0, 1, -1, 0.5, -0.5, 1.5, -1.5, 0.75, -0.75, 0];
        var readings = offsets.Select(offset => 50.81 + offset * (16.9 / 15)).ToArray();

        var limits = IndividualsChart.Compute(readings);

        const double roundingTolerance = 0.00005; // Half a unit in the fourth decimal place.
        Assert.Equal(50.81, limits.Center, 1e-10);
        Assert.Equal(1.8778, limits.MeanMovingRange, roundingTolerance);
        Assert.Equal(45.8159, limits.Lcl, roundingTolerance);
        Assert.Equal(55.8041, limits.Ucl, roundingTolerance);
        // The moving-range upper limit is derived using D4 = 3.267 for n = 2 from NIST §6.3.2.1.
        // https://www.itl.nist.gov/div898/handbook/pmc/section3/pmc321.htm
        Assert.Equal(6.1347, limits.MrUcl, roundingTolerance);
    }

    [Fact]
    public void Capability_MatchesNistCapabilityIndexExample()
    {
        // NIST/SEMATECH e-Handbook, §6.1.6, What is Process Capability?, Capability Index Example.
        // https://www.itl.nist.gov/div898/handbook/pmc/section1/pmc16.htm
        // Fictional observations: mean 16 and sample variance 200/50 = 4. The published example
        // has specification limits 8 and 20, Cp 1.0, and Cpk 0.6667.
        var readings = Enumerable.Repeat(14.0, 25).Append(16.0).Concat(Enumerable.Repeat(18.0, 25)).ToArray();

        var result = Capability.FromSamples(readings, lsl: 8, usl: 20);

        Assert.Equal(16.0, result.Mean, 1e-10);
        Assert.Equal(2.0, result.Sigma, 1e-10);
        Assert.Equal(1.0, result.Cp, 1e-10);
        Assert.Equal(0.6667, result.Cpk, 0.00005); // Half a unit in the fourth decimal place.
    }

    [Fact]
    public void Capability_MeanOnSpecificationLimit_HasZeroCpk()
    {
        // Boundary from the two-sided Cpk formula in NIST/SEMATECH e-Handbook §6.1.6.
        // https://www.itl.nist.gov/div898/handbook/pmc/section1/pmc16.htm
        var result = Capability.Compute(mean: 20, sigma: 2, lsl: 8, usl: 20);

        Assert.Equal(1.0, result.Cp);
        Assert.Equal(0.0, result.Cpk);
    }
}
