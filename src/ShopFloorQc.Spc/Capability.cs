namespace ShopFloorQc.Spc;

/// <summary>Process capability indices.</summary>
/// <param name="Mean">Process mean used.</param>
/// <param name="Sigma">Process sigma used.</param>
/// <param name="Cp">Potential capability (USL - LSL) / 6 sigma.</param>
/// <param name="Cpk">Actual capability min(USL - mean, mean - LSL) / 3 sigma.</param>
public sealed record CapabilityResult(double Mean, double Sigma, double Cp, double Cpk);

/// <summary>Computes Cp / Cpk against two-sided specification limits.</summary>
public static class Capability
{
    /// <summary>Compute Cp/Cpk from a known mean and sigma (e.g. sigma-within from an X-bar/R chart).</summary>
    public static CapabilityResult Compute(double mean, double sigma, double lsl, double usl)
    {
        if (!(usl > lsl))
        {
            throw new ArgumentException("USL must be greater than LSL.", nameof(usl));
        }

        if (!(sigma > 0) || double.IsInfinity(sigma))
        {
            throw new ArgumentOutOfRangeException(nameof(sigma), sigma, "Sigma must be a positive finite number.");
        }

        var cp = (usl - lsl) / (6 * sigma);
        var cpk = Math.Min(usl - mean, mean - lsl) / (3 * sigma);
        return new CapabilityResult(mean, sigma, cp, cpk);
    }

    /// <summary>Compute Cp/Cpk using the sample mean and sample standard deviation of individual values.</summary>
    public static CapabilityResult FromSamples(IReadOnlyList<double> values, double lsl, double usl)
        => Compute(Statistics.Mean(values), Statistics.SampleStdDev(values), lsl, usl);
}
