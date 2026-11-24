namespace ShopFloorQc.ModbusSimulator;

/// <summary>
/// Generates normally distributed measurements around a nominal value, with an optional
/// mean shift so downstream SPC rules can be exercised. Deterministic for a given seed.
/// </summary>
public sealed class MeasurementGenerator
{
    private readonly Random _random;

    /// <summary>Create a generator.</summary>
    public MeasurementGenerator(double nominal, double sigma, int seed)
    {
        Nominal = nominal;
        Sigma = sigma;
#pragma warning disable CA5394 // Not used for security purposes: synthetic sensor data only.
        _random = new Random(seed);
#pragma warning restore CA5394
    }

    /// <summary>Process nominal value.</summary>
    public double Nominal { get; }

    /// <summary>Process sigma.</summary>
    public double Sigma { get; }

    /// <summary>Additive mean shift applied to subsequent samples.</summary>
    public double Shift { get; set; }

    /// <summary>Next sample (Box-Muller transform).</summary>
    public double Next()
    {
#pragma warning disable CA5394
        var u1 = 1.0 - _random.NextDouble();
        var u2 = _random.NextDouble();
#pragma warning restore CA5394
        var standardNormal = Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2.0 * Math.PI * u2);
        return Nominal + Shift + (Sigma * standardNormal);
    }
}
