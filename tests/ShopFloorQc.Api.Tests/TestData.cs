using ShopFloorQc.Storage;

namespace ShopFloorQc.Api.Tests;

internal static class TestData
{
    public static readonly DateTimeOffset T0 = new(2026, 11, 24, 8, 0, 0, TimeSpan.Zero);

    // Deterministic in-control pattern around 25.00 with non-zero moving ranges.
    public static readonly double[] InControl = { 25.02, 24.97, 25.01, 24.99, 25.03, 24.98, 25.00, 25.01, 24.98, 25.02 };

    public static MeasurementRecord M(string device, string characteristic, int second, double value)
        => new(device, characteristic, value, T0.AddSeconds(second));

    /// <summary>press-01/bore: 30 in-control points then an outlier; frozen limits from the first 10. lathe-02/od: 5 points, no limits.</summary>
    public static async Task<InMemoryQcStore> SeededAsync()
    {
        var store = new InMemoryQcStore();
        var bore = Enumerable.Range(0, 30).Select(i => M("press-01", "bore", i, InControl[i % InControl.Length])).Append(M("press-01", "bore", 30, 26.0)).ToArray();
        await store.AddMeasurementsAsync(bore, CancellationToken.None);
        await store.AddMeasurementsAsync(Enumerable.Range(0, 5).Select(i => M("lathe-02", "od", i, 10 + (i * 0.01))).ToArray(), CancellationToken.None);
        var limits = Spc.IndividualsChart.Compute(InControl);
        await store.UpsertLimitsAsync(new LimitsRecord("press-01", "bore", limits.Center, limits.Sigma, limits.Ucl, limits.Lcl, limits.MrUcl, 10, T0.AddSeconds(9)), CancellationToken.None);
        await store.UpsertDeviceStatusAsync(new DeviceStatusRecord("press-01", "Connected", T0.AddSeconds(30), T0.AddSeconds(30), 0, T0.AddSeconds(30)), CancellationToken.None);
        await store.UpsertDeviceStatusAsync(new DeviceStatusRecord("mill-03", "Failing", null, null, 7, T0.AddSeconds(30)), CancellationToken.None);
        await store.AddViolationsAsync(new[]
        {
            new ViolationRecord("press-01", "bore", 1, 26.0, T0.AddSeconds(30)),
            new ViolationRecord("press-01", "bore", 4, 25.1, T0.AddSeconds(20)),
            new ViolationRecord("lathe-02", "od", 2, 10.5, T0.AddSeconds(25)),
        }, CancellationToken.None);
        return store;
    }
}
