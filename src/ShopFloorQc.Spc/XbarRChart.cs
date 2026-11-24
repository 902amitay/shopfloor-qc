namespace ShopFloorQc.Spc;

/// <summary>Control limits for an X-bar / R chart pair.</summary>
/// <param name="SubgroupSize">Subgroup size n.</param>
/// <param name="GrandMean">Grand mean (X-double-bar), the X-bar center line.</param>
/// <param name="MeanRange">Mean range (R-bar), the R center line.</param>
/// <param name="XbarUcl">X-bar upper control limit.</param>
/// <param name="XbarLcl">X-bar lower control limit.</param>
/// <param name="RUcl">R upper control limit.</param>
/// <param name="RLcl">R lower control limit.</param>
/// <param name="SigmaWithin">Estimated within-subgroup sigma (R-bar / d2).</param>
/// <param name="SubgroupMeans">Mean of each subgroup, in input order.</param>
/// <param name="SubgroupRanges">Range of each subgroup, in input order.</param>
public sealed record XbarRLimits(
    int SubgroupSize,
    double GrandMean,
    double MeanRange,
    double XbarUcl,
    double XbarLcl,
    double RUcl,
    double RLcl,
    double SigmaWithin,
    IReadOnlyList<double> SubgroupMeans,
    IReadOnlyList<double> SubgroupRanges);

/// <summary>Computes Shewhart X-bar / R control limits from rational subgroups.</summary>
public static class XbarRChart
{
    /// <summary>Compute limits. All subgroups must have the same size (2..10).</summary>
    public static XbarRLimits Compute(IReadOnlyList<IReadOnlyList<double>> subgroups)
    {
        ArgumentNullException.ThrowIfNull(subgroups);
        if (subgroups.Count == 0)
        {
            throw new ArgumentException("At least one subgroup is required.", nameof(subgroups));
        }

        var n = subgroups[0].Count;
        var means = new double[subgroups.Count];
        var ranges = new double[subgroups.Count];
        for (var i = 0; i < subgroups.Count; i++)
        {
            if (subgroups[i].Count != n)
            {
                throw new ArgumentException("All subgroups must have the same size.", nameof(subgroups));
            }

            means[i] = Statistics.Mean(subgroups[i]);
            ranges[i] = Statistics.Range(subgroups[i]);
        }

        var a2 = ControlChartConstants.A2(n);
        var grandMean = Statistics.Mean(means);
        var rBar = Statistics.Mean(ranges);

        return new XbarRLimits(
            n,
            grandMean,
            rBar,
            XbarUcl: grandMean + (a2 * rBar),
            XbarLcl: grandMean - (a2 * rBar),
            RUcl: ControlChartConstants.D4(n) * rBar,
            RLcl: ControlChartConstants.D3(n) * rBar,
            SigmaWithin: rBar / ControlChartConstants.D2(n),
            means,
            ranges);
    }
}
