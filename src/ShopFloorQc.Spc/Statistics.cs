namespace ShopFloorQc.Spc;

/// <summary>Basic descriptive statistics used by the SPC calculations.</summary>
public static class Statistics
{
    /// <summary>Arithmetic mean of a non-empty sequence.</summary>
    public static double Mean(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            throw new ArgumentException("At least one value is required.", nameof(values));
        }

        double sum = 0;
        for (var i = 0; i < values.Count; i++)
        {
            sum += values[i];
        }

        return sum / values.Count;
    }

    /// <summary>Sample standard deviation (n - 1 denominator). Requires at least two values.</summary>
    public static double SampleStdDev(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count < 2)
        {
            throw new ArgumentException("At least two values are required.", nameof(values));
        }

        var mean = Mean(values);
        double sumSq = 0;
        for (var i = 0; i < values.Count; i++)
        {
            var d = values[i] - mean;
            sumSq += d * d;
        }

        return Math.Sqrt(sumSq / (values.Count - 1));
    }

    /// <summary>Range (max - min) of a non-empty sequence.</summary>
    public static double Range(IReadOnlyList<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
        {
            throw new ArgumentException("At least one value is required.", nameof(values));
        }

        double min = values[0], max = values[0];
        for (var i = 1; i < values.Count; i++)
        {
            min = Math.Min(min, values[i]);
            max = Math.Max(max, values[i]);
        }

        return max - min;
    }
}
