namespace ShopFloorQc.Storage.Tests;

public class AlertRulesTests
{
    [Theory]
    [InlineData(1, AlertSeverity.High)]
    [InlineData(2, AlertSeverity.Medium)]
    [InlineData(3, AlertSeverity.Medium)]
    [InlineData(4, AlertSeverity.Medium)]
    public void FromRule_MapsStaticTable(int rule, string severity) => Assert.Equal(severity, AlertSeverity.FromRule(rule));

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(-1)]
    public void FromRule_RejectsUnknownRules(int rule) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AlertSeverity.FromRule(rule));

    [Fact]
    public void NormalizeNote_Trims_AndRejectsTooLong()
    {
        Assert.Null(AlertFieldLimits.NormalizeNote(null));
        Assert.Null(AlertFieldLimits.NormalizeNote("  "));
        Assert.Equal("looks real", AlertFieldLimits.NormalizeNote("  looks real  "));
        var tooLong = new string('x', AlertFieldLimits.NoteMaxLength + 1);
        var ex = Assert.Throws<ArgumentException>(() => AlertFieldLimits.NormalizeNote(tooLong));
        Assert.Equal("note", ex.ParamName);
    }

    [Fact]
    public void NormalizeNote_RejectsControlAndBidiCharacters_AllowsTabCrLf()
    {
        Assert.Equal("ok\tline", AlertFieldLimits.NormalizeNote("ok\tline"));
        Assert.Equal("a\r\nb", AlertFieldLimits.NormalizeNote("a\r\nb"));
        foreach (var note in new[]
        {
            "abc\0def",
            "\0",
            "bell\u0007here",
            "esc\u001b",
            "del\u007f",
            "c1\u0085",
            "bidi\u202e",
            "lri\u2066",
            "rlo\u202ehidden",
        })
        {
            var ex = Assert.Throws<ArgumentException>(() => AlertFieldLimits.NormalizeNote(note));
            Assert.Equal("note", ex.ParamName);
        }
    }

    [Fact]
    public void TruncateToMicroseconds_DropsSubMicrosecondTicks()
    {
        var value = new DateTimeOffset(2026, 12, 1, 13, 20, 58, 198, TimeSpan.Zero).AddTicks(1);
        var truncated = AlertFieldLimits.TruncateToMicroseconds(value);
        Assert.Equal(0, truncated.Ticks % 10);
        Assert.Equal(value.Ticks - 1, truncated.Ticks);
        Assert.Equal(truncated, AlertFieldLimits.TruncateToMicroseconds(truncated));
    }

    [Fact]
    public void AlertStates_AreExactAndCaseSensitive()
    {
        Assert.True(AlertStates.IsDefined(AlertStates.Open));
        Assert.True(AlertStates.IsDefined(AlertStates.Acknowledged));
        Assert.False(AlertStates.IsDefined("open"));
        Assert.False(AlertStates.IsDefined("Closed"));
        Assert.False(AlertStates.IsDefined(null));
    }
}

public class InMemoryAlertTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task AddViolations_CreatesOpenAlerts_AndAcknowledgeIsIdempotent()
    {
        var store = new InMemoryQcStore();
        await store.AddViolationsAsync(
        [
            new ViolationRecord("press-01", "bore", 1, 26, T0),
            new ViolationRecord("lathe-02", "od", 2, 10.5, T0.AddSeconds(1)),
        ], default);

        var all = await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 10), default);
        Assert.Equal([AlertSeverity.Medium, AlertSeverity.High], all.Select(a => a.Severity));
        Assert.All(all, a => Assert.Equal(AlertStates.Open, a.State));

        var first = all.Single(a => a.Rule == 1);
        var at = T0.AddMinutes(5);
        var acked = await store.AcknowledgeAlertAsync(first.Id, "shopfloorqc-tests|qe", "looks real", at, default);
        Assert.Equal(AcknowledgeAlertStatus.Acknowledged, acked.Status);
        Assert.Equal(("shopfloorqc-tests|qe", at, "looks real", AlertStates.Acknowledged),
            (acked.Alert!.AcknowledgedBy, acked.Alert.AcknowledgedAt, acked.Alert.Note, acked.Alert.State));

        var again = await store.AcknowledgeAlertAsync(first.Id, "shopfloorqc-tests|other", "should be ignored", T0.AddHours(1), default);
        Assert.Equal(AcknowledgeAlertStatus.AlreadyAcknowledged, again.Status);
        Assert.Equal(acked.Alert, again.Alert);

        Assert.Equal(AcknowledgeAlertStatus.NotFound,
            (await store.AcknowledgeAlertAsync(999, "shopfloorqc-tests|qe", null, at, default)).Status);

        var open = await store.ListAlertsAsync(AlertStates.Open, null, new QueryWindow(null, null, 10), default);
        Assert.Equal(2, Assert.Single(open).Rule);
        var press = await store.ListAlertsAsync(null, "press-01", new QueryWindow(null, null, 10), default);
        Assert.Equal(1, Assert.Single(press).Rule);
    }

    [Fact]
    public async Task Acknowledge_RejectsEmptyAcknowledgerAndOverlongNote()
    {
        var store = new InMemoryQcStore();
        await store.AddViolationsAsync([new ViolationRecord("d", "c", 1, 1, T0)], default);
        var id = Assert.Single(await store.ListAlertsAsync(null, null, new QueryWindow(null, null, 1), default)).Id;

        await Assert.ThrowsAsync<ArgumentException>(() => store.AcknowledgeAlertAsync(id, " ", null, T0, default));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            store.AcknowledgeAlertAsync(id, "iss|sub", new string('x', AlertFieldLimits.NoteMaxLength + 1), T0, default));
    }
}
