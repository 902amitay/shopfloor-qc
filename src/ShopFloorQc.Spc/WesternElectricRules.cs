namespace ShopFloorQc.Spc;

/// <summary>Identifies a Western Electric run rule.</summary>
public enum WesternElectricRule
{
    /// <summary>Rule 1: one point beyond 3 sigma.</summary>
    Rule1BeyondThreeSigma = 1,

    /// <summary>Rule 2: two of three consecutive points beyond 2 sigma on the same side.</summary>
    Rule2TwoOfThreeBeyondTwoSigma = 2,

    /// <summary>Rule 3: four of five consecutive points beyond 1 sigma on the same side.</summary>
    Rule3FourOfFiveBeyondOneSigma = 3,

    /// <summary>Rule 4: eight consecutive points on the same side of the center line.</summary>
    Rule4EightOnOneSide = 4,
}

/// <summary>A rule violation. <paramref name="Index"/> is the index of the point that completes the pattern.</summary>
public sealed record RuleViolation(WesternElectricRule Rule, int Index);

/// <summary>Evaluates Western Electric rules 1-4 against a series of plotted points.</summary>
public static class WesternElectricRules
{
    /// <summary>Evaluate all four rules. Each (rule, index) pair is reported at most once.</summary>
    public static IReadOnlyList<RuleViolation> Evaluate(IReadOnlyList<double> points, double center, double sigma)
    {
        ArgumentNullException.ThrowIfNull(points);
        if (!(sigma > 0) || double.IsInfinity(sigma))
        {
            throw new ArgumentOutOfRangeException(nameof(sigma), sigma, "Sigma must be a positive finite number.");
        }

        var z = new double[points.Count];
        for (var i = 0; i < points.Count; i++)
        {
            z[i] = (points[i] - center) / sigma;
        }

        var violations = new List<RuleViolation>();
        for (var i = 0; i < z.Length; i++)
        {
            if (Math.Abs(z[i]) > 3)
            {
                violations.Add(new RuleViolation(WesternElectricRule.Rule1BeyondThreeSigma, i));
            }

            if (KOfNBeyond(z, i, k: 2, n: 3, limit: 2))
            {
                violations.Add(new RuleViolation(WesternElectricRule.Rule2TwoOfThreeBeyondTwoSigma, i));
            }

            if (KOfNBeyond(z, i, k: 4, n: 5, limit: 1))
            {
                violations.Add(new RuleViolation(WesternElectricRule.Rule3FourOfFiveBeyondOneSigma, i));
            }

            if (RunOnOneSide(z, i, 8))
            {
                violations.Add(new RuleViolation(WesternElectricRule.Rule4EightOnOneSide, i));
            }
        }

        return violations;
    }

    // True when the window ending at i contains at least k points beyond +limit, or at least k beyond -limit,
    // and point i itself is one of them (so the violation is flagged on the point that completes the pattern).
    private static bool KOfNBeyond(double[] z, int i, int k, int n, double limit)
    {
        if (i < n - 1)
        {
            return false;
        }

        foreach (var sign in new[] { 1.0, -1.0 })
        {
            if (sign * z[i] <= limit)
            {
                continue;
            }

            var count = 0;
            for (var j = i - n + 1; j <= i; j++)
            {
                if (sign * z[j] > limit)
                {
                    count++;
                }
            }

            if (count >= k)
            {
                return true;
            }
        }

        return false;
    }

    private static bool RunOnOneSide(double[] z, int i, int length)
    {
        if (i < length - 1)
        {
            return false;
        }

        var above = true;
        var below = true;
        for (var j = i - length + 1; j <= i; j++)
        {
            above &= z[j] > 0;
            below &= z[j] < 0;
        }

        return above || below;
    }
}
