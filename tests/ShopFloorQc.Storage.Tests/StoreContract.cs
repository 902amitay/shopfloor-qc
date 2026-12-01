namespace ShopFloorQc.Storage.Tests;

/// <summary>Behaviour every <see cref="IQcStore"/> must have; run against the in-memory and the PostgreSQL store.</summary>
internal static class StoreContract
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 24, 8, 0, 0, TimeSpan.Zero);
    private static readonly QueryWindow All = new(null, null, 1000);

    private static MeasurementRecord M(string device, string ch, double value, int second) => new(device, ch, value, T0.AddSeconds(second));

    public static async Task Measurements_MostRecentN_ReturnedOldestFirst(IQcStore store)
    {
        await store.AddMeasurementsAsync(Enumerable.Range(0, 20).Select(i => M("press-01", "bore", 25 + (i / 100.0), i)).ToList(), default);
        await store.AddMeasurementsAsync([M("press-01", "depth", 1, 0)], default);

        var last5 = await store.GetMeasurementsAsync("press-01", "bore", new QueryWindow(null, null, 5), default);

        Assert.Equal(Enumerable.Range(15, 5).Select(i => T0.AddSeconds(i)), last5.Select(m => m.Timestamp));
        Assert.Equal(25.19, last5[^1].Value, 10);
        Assert.All(last5, m => Assert.Equal(("press-01", "bore"), (m.Device, m.Characteristic)));
    }

    public static async Task Measurements_Window_FromInclusive_ToExclusive(IQcStore store)
    {
        await store.AddMeasurementsAsync(Enumerable.Range(0, 20).Select(i => M("press-01", "bore", i, i)).ToList(), default);

        var window = await store.GetMeasurementsAsync("press-01", "bore", new QueryWindow(T0.AddSeconds(5), T0.AddSeconds(10), 100), default);

        Assert.Equal([5, 6, 7, 8, 9], window.Select(m => m.Value));
    }

    public static async Task Measurements_UnknownCharacteristic_IsEmpty(IQcStore store)
    {
        await store.AddMeasurementsAsync([M("press-01", "bore", 1, 0)], default);

        Assert.Empty(await store.GetMeasurementsAsync("press-01", "nope", All, default));
        Assert.Empty(await store.GetMeasurementsAsync("other", "bore", All, default));
    }

    public static async Task Names_AreCaseSensitive(IQcStore store)
    {
        await store.AddMeasurementsAsync([M("Press-01", "bore", 1, 0), M("press-01", "bore", 2, 1)], default);

        var upper = await store.GetMeasurementsAsync("Press-01", "bore", All, default);

        Assert.Equal([1.0], upper.Select(m => m.Value));
        Assert.Equal(2, (await store.ListCharacteristicsAsync(null, default)).Count);
    }

    public static async Task Timestamps_WithOffset_RoundTripAsSameInstant(IQcStore store)
    {
        var local = new DateTimeOffset(2026, 11, 24, 10, 0, 0, TimeSpan.FromHours(2)); // 08:00Z
        await store.AddMeasurementsAsync([new MeasurementRecord("press-01", "bore", 1, local)], default);

        var read = Assert.Single(await store.GetMeasurementsAsync("press-01", "bore", new QueryWindow(T0, T0.AddSeconds(1), 10), default));

        Assert.Equal(local.UtcTicks, read.Timestamp.UtcTicks);
    }

    public static async Task Characteristics_CountAndLast_FilteredAndOrdered(IQcStore store)
    {
        await store.AddMeasurementsAsync([M("press-01", "bore", 1, 0), M("press-01", "bore", 2, 7), M("press-01", "Depth", 3, 3), M("lathe-02", "od", 4, 1)], default);

        var all = await store.ListCharacteristicsAsync(null, default);
        var press = await store.ListCharacteristicsAsync("press-01", default);

        Assert.Equal([("lathe-02", "od"), ("press-01", "Depth"), ("press-01", "bore")], all.Select(c => (c.Device, c.Characteristic)));
        var bore = Assert.Single(press, c => c.Characteristic == "bore");
        Assert.Equal(2, bore.MeasurementCount);
        Assert.Equal(T0.AddSeconds(7).UtcTicks, bore.LastTimestamp!.Value.UtcTicks);
        Assert.Equal(2, press.Count);
    }

    public static async Task Limits_Missing_IsNull_Upsert_Replaces(IQcStore store)
    {
        Assert.Null(await store.GetLimitsAsync("press-01", "bore", default));

        await store.UpsertLimitsAsync(new LimitsRecord("press-01", "bore", 25, 0.01, 25.03, 24.97, 0.0369, 25, T0), default);
        await store.UpsertLimitsAsync(new LimitsRecord("press-01", "bore", 26, 0.02, 26.06, 25.94, 0.0738, 30, T0.AddHours(1)), default);

        var limits = await store.GetLimitsAsync("press-01", "bore", default);
        Assert.NotNull(limits);
        Assert.Equal((26.0, 0.02, 26.06, 25.94, 0.0738, 30), (limits.Center, limits.Sigma, limits.Ucl, limits.Lcl, limits.MrUcl, limits.BaselineSize));
        Assert.Equal(T0.AddHours(1).UtcTicks, limits.EstablishedAt.UtcTicks);
        Assert.Null(await store.GetLimitsAsync("press-01", "other", default));
    }

    public static async Task DeviceStatus_Upsert_Replaces_OrderedOrdinal(IQcStore store)
    {
        await store.UpsertDeviceStatusAsync(new DeviceStatusRecord("press-01", "Connected", T0, T0, 0, T0), default);
        await store.UpsertDeviceStatusAsync(new DeviceStatusRecord("Mill-03", "Unknown", null, null, 0, T0), default);
        await store.UpsertDeviceStatusAsync(new DeviceStatusRecord("press-01", "Failing", T0, T0, 3, T0.AddMinutes(1)), default);

        var devices = await store.ListDevicesAsync(default);

        Assert.Equal(["Mill-03", "press-01"], devices.Select(d => d.Device));
        var press = devices[1];
        Assert.Equal(("Failing", 3), (press.State, press.ConsecutiveFailures));
        Assert.Equal(T0.AddMinutes(1).UtcTicks, press.UpdatedAt.UtcTicks);
        Assert.Null(devices[0].LastSuccess);
    }

    public static async Task Violations_NewestFirst_Filtered_Windowed_Limited(IQcStore store)
    {
        await store.AddViolationsAsync(
        [
            new ViolationRecord("press-01", "bore", 1, 26, T0.AddSeconds(1)),
            new ViolationRecord("press-01", "bore", 2, 25.5, T0.AddSeconds(2)),
            new ViolationRecord("press-01", "depth", 3, 1, T0.AddSeconds(3)),
            new ViolationRecord("lathe-02", "od", 4, 2, T0.AddSeconds(4)),
        ], default);

        var all = await store.ListViolationsAsync(null, null, All, default);
        var press = await store.ListViolationsAsync("press-01", null, All, default);
        var bore = await store.ListViolationsAsync("press-01", "bore", All, default);
        var window = await store.ListViolationsAsync(null, null, new QueryWindow(T0.AddSeconds(2), T0.AddSeconds(4), 10), default);
        var limited = await store.ListViolationsAsync(null, null, new QueryWindow(null, null, 1), default);

        Assert.Equal([4, 3, 2, 1], all.Select(v => v.Rule));
        Assert.Equal([3, 2, 1], press.Select(v => v.Rule));
        Assert.Equal([2, 1], bore.Select(v => v.Rule));
        Assert.Equal([3, 2], window.Select(v => v.Rule));
        Assert.Equal(4, Assert.Single(limited).Rule);
    }

    public static async Task Alerts_CreatedWithViolations_FilteredPagedAndAcknowledged(IQcStore store)
    {
        await store.AddViolationsAsync(
        [
            new ViolationRecord("press-01", "bore", 1, 26, T0.AddSeconds(1)),
            new ViolationRecord("press-01", "bore", 2, 25.5, T0.AddSeconds(2)),
            new ViolationRecord("press-01", "depth", 3, 1, T0.AddSeconds(3)),
            new ViolationRecord("lathe-02", "od", 4, 2, T0.AddSeconds(4)),
        ], default);

        var all = await store.ListAlertsAsync(null, null, All, default);
        var press = await store.ListAlertsAsync(null, "press-01", All, default);
        var window = await store.ListAlertsAsync(null, null, new QueryWindow(T0.AddSeconds(2), T0.AddSeconds(4), 10), default);
        var limited = await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 1), default);

        Assert.Equal([4, 3, 2, 1], all.Select(a => a.Rule));
        Assert.Equal([AlertSeverity.Medium, AlertSeverity.Medium, AlertSeverity.Medium, AlertSeverity.High], all.Select(a => a.Severity));
        Assert.All(all, a => Assert.Equal(AlertStates.Open, a.State));
        Assert.Equal([3, 2, 1], press.Select(a => a.Rule));
        Assert.Equal([3, 2], window.Select(a => a.Rule));
        Assert.Equal(4, Assert.Single(limited).Rule);

        var high = all.Single(a => a.Rule == 1);
        var at = T0.AddMinutes(10);
        var first = await store.AcknowledgeAlertAsync(high.Id, "iss|qe", "first", at, default);
        Assert.Equal(AcknowledgeAlertStatus.Acknowledged, first.Status);
        var second = await store.AcknowledgeAlertAsync(high.Id, "iss|other", "second", T0.AddHours(1), default);
        Assert.Equal(AcknowledgeAlertStatus.AlreadyAcknowledged, second.Status);
        Assert.Equal(first.Alert, second.Alert);

        var open = await store.ListAlertsAsync(AlertStates.Open, null, All, default);
        Assert.Equal([4, 3, 2], open.Select(a => a.Rule));
        var acked = await store.ListAlertsAsync(AlertStates.Acknowledged, null, All, default);
        Assert.Equal(1, Assert.Single(acked).Rule);
    }

    public static async Task Alerts_RejectDisallowedNotes_AndTruncateAcknowledgedAt(IQcStore store)
    {
        await store.AddViolationsAsync(
        [
            new ViolationRecord("press-01", "bore", 1, 26, T0),
            new ViolationRecord("lathe-02", "od", 2, 10.5, T0.AddSeconds(1)),
        ], default);
        var all = await store.ListAlertsAsync(null, null, All, default);
        var firstId = all.Single(a => a.Rule == 1).Id;
        var secondId = all.Single(a => a.Rule == 2).Id;

        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.AcknowledgeAlertAsync(firstId, "iss|qe", "abc\0def", T0, default));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.AcknowledgeAlertAsync(firstId, "iss|qe", "bidi\u202e", T0, default));
        Assert.Equal(AlertStates.Open, (await store.ListAlertsAsync(null, null, All, default)).Single(a => a.Id == firstId).State);

        var at = T0.AddTicks(7);
        var acked = await store.AcknowledgeAlertAsync(firstId, "iss|qe", "ok\tline\n2", at, default);
        Assert.Equal(AcknowledgeAlertStatus.Acknowledged, acked.Status);
        Assert.Equal(AlertFieldLimits.TruncateToMicroseconds(at), acked.Alert!.AcknowledgedAt);
        Assert.Equal(0, acked.Alert.AcknowledgedAt!.Value.Ticks % 10);
        Assert.Equal("ok\tline\n2", acked.Alert.Note);

        var again = await store.AcknowledgeAlertAsync(firstId, "iss|other", "ignored", at.AddMinutes(1), default);
        Assert.Equal(acked.Alert, again.Alert);

        var second = await store.AcknowledgeAlertAsync(secondId, "iss|qe", null, at, default);
        Assert.Equal(AcknowledgeAlertStatus.Acknowledged, second.Status);
    }

    public static async Task EmptyBatches_AreNoOps_AndPingSucceeds(IQcStore store)
    {
        await store.AddMeasurementsAsync([], default);
        await store.AddViolationsAsync([], default);

        Assert.Empty(await store.ListDevicesAsync(default));
        Assert.Empty(await store.ListCharacteristicsAsync(null, default));
        Assert.True(await store.PingAsync(default));
    }
}
