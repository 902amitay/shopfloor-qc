namespace ShopFloorQc.Spc;

/// <summary>
/// Standard Shewhart control chart constants (A2, D3, D4, d2) for subgroup sizes 2..10,
/// as tabulated in common SPC references (e.g. ASTM E2587 / Montgomery, Introduction to SQC).
/// </summary>
public static class ControlChartConstants
{
    private static readonly double[] A2Table = { 1.880, 1.023, 0.729, 0.577, 0.483, 0.419, 0.373, 0.337, 0.308 };
    private static readonly double[] D3Table = { 0, 0, 0, 0, 0, 0.076, 0.136, 0.184, 0.223 };
    private static readonly double[] D4Table = { 3.267, 2.574, 2.282, 2.114, 2.004, 1.924, 1.864, 1.816, 1.777 };
    private static readonly double[] D2Table = { 1.128, 1.693, 2.059, 2.326, 2.534, 2.704, 2.847, 2.970, 3.078 };

    /// <summary>Smallest supported subgroup size.</summary>
    public const int MinSubgroupSize = 2;

    /// <summary>Largest supported subgroup size.</summary>
    public const int MaxSubgroupSize = 10;

    /// <summary>A2 factor for X-bar limits.</summary>
    public static double A2(int n) => A2Table[Index(n)];

    /// <summary>D3 factor for the R-chart lower limit.</summary>
    public static double D3(int n) => D3Table[Index(n)];

    /// <summary>D4 factor for the R-chart upper limit.</summary>
    public static double D4(int n) => D4Table[Index(n)];

    /// <summary>d2 factor relating mean range to within-subgroup sigma.</summary>
    public static double D2(int n) => D2Table[Index(n)];

    private static int Index(int n)
    {
        if (n < MinSubgroupSize || n > MaxSubgroupSize)
        {
            throw new ArgumentOutOfRangeException(nameof(n), n, $"Subgroup size must be between {MinSubgroupSize} and {MaxSubgroupSize}.");
        }

        return n - MinSubgroupSize;
    }
}
