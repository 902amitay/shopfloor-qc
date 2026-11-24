using ShopFloorQc.Spc;
using ShopFloorQc.Storage;

namespace ShopFloorQc.Api;

/// <summary>Builds the individuals-chart state of a characteristic from stored measurements and limits.</summary>
public static class ChartBuilder
{
    /// <summary>
    /// Evaluate Western Electric rules 1-4 on <paramref name="measurements"/> (oldest first). Frozen limits from the
    /// gateway are preferred; without them, provisional limits are computed from the oldest
    /// <paramref name="baselineSize"/> points when there are enough of them and they vary. Provisional limits are
    /// estimated from the same points they are tested against, so they are an indication, not a Phase II test.
    /// </summary>
    public static ChartDto Build(string device, string characteristic, IReadOnlyList<MeasurementRecord> measurements, LimitsRecord? frozen, int baselineSize)
    {
        ArgumentNullException.ThrowIfNull(measurements);
        var values = measurements.Select(m => m.Value).ToArray();
        LimitsDto? limits = null;
        if (frozen is not null)
        {
            limits = new LimitsDto("frozen", frozen.Center, frozen.Sigma, frozen.Ucl, frozen.Lcl, frozen.MrUcl, frozen.BaselineSize, frozen.EstablishedAt);
        }
        else if (values.Length >= baselineSize)
        {
            var computed = IndividualsChart.Compute(values.Take(baselineSize).ToArray());
            if (computed.Sigma > 0)
            {
                limits = new LimitsDto("provisional", computed.Center, computed.Sigma, computed.Ucl, computed.Lcl, computed.MrUcl, baselineSize, null);
            }
        }

        var rulesByIndex = new List<int>[values.Length];
        if (limits is not null && limits.Sigma > 0 && values.Length > 0)
        {
            foreach (var v in WesternElectricRules.Evaluate(values, limits.Center, limits.Sigma))
            {
                (rulesByIndex[v.Index] ??= new List<int>()).Add((int)v.Rule);
            }
        }

        var points = new List<ChartPointDto>(values.Length);
        for (var i = 0; i < values.Length; i++)
        {
            double? mr = i == 0 ? null : Math.Abs(values[i] - values[i - 1]);
            points.Add(new ChartPointDto(measurements[i].Timestamp, values[i], mr, (IReadOnlyList<int>?)rulesByIndex[i]?.Order().ToArray() ?? Array.Empty<int>()));
        }

        var status = limits is null ? "baseline-pending" : points.Any(p => p.Rules.Count > 0) ? "out-of-control" : "in-control";
        return new ChartDto(device, characteristic, status, limits, points);
    }

    /// <summary>Display name of a rule number.</summary>
    public static string RuleName(int rule) => Enum.IsDefined(typeof(WesternElectricRule), rule) ? ((WesternElectricRule)rule).ToString() : $"Rule{rule}";
}
