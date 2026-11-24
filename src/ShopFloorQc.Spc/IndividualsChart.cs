namespace ShopFloorQc.Spc;

/// <summary>Control limits for an individuals (I-MR) chart.</summary>
/// <param name="Center">Center line (mean of the baseline values).</param>
/// <param name="MeanMovingRange">Mean moving range (MR-bar) of consecutive baseline values.</param>
/// <param name="Sigma">Estimated process sigma, MR-bar / d2 (d2 = 1.128 for n = 2).</param>
/// <param name="Ucl">Upper control limit, Center + 3 sigma.</param>
/// <param name="Lcl">Lower control limit, Center - 3 sigma.</param>
/// <param name="MrUcl">Moving-range chart upper limit, D4 * MR-bar (D4 = 3.267 for n = 2).</param>
public sealed record IndividualsLimits(double Center, double MeanMovingRange, double Sigma, double Ucl, double Lcl, double MrUcl);

/// <summary>
/// Individuals / moving-range chart. Sigma is estimated from the average moving range, which is
/// robust to a slow drift inside the baseline, and the limits are meant to be frozen once established
/// (Phase I baseline -> Phase II monitoring).
/// </summary>
public static class IndividualsChart
{
    /// <summary>Compute limits from at least two baseline values.</summary>
    public static IndividualsLimits Compute(IReadOnlyList<double> baseline)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        if (baseline.Count < 2)
        {
            throw new ArgumentException("At least two values are required.", nameof(baseline));
        }

        double mrSum = 0;
        for (var i = 1; i < baseline.Count; i++)
        {
            mrSum += Math.Abs(baseline[i] - baseline[i - 1]);
        }

        var center = Statistics.Mean(baseline);
        var mrBar = mrSum / (baseline.Count - 1);
        var sigma = mrBar / ControlChartConstants.D2(2);
        return new IndividualsLimits(center, mrBar, sigma, center + (3 * sigma), center - (3 * sigma), ControlChartConstants.D4(2) * mrBar);
    }
}
