using ShopFloorQc.Storage;

namespace ShopFloorQc.Api.Tests;

public class UnitTests
{
    [Fact]
    public void Chart_ProvisionalLimits_FromOldestBaselinePoints()
    {
        var data = Enumerable.Range(0, 12).Select(i => TestData.M("d", "c", i, TestData.InControl[i % 10])).Append(TestData.M("d", "c", 12, 30.0)).ToArray();

        var chart = ChartBuilder.Build("d", "c", data, frozen: null, baselineSize: 10);

        Assert.Equal("provisional", chart.Limits!.Source);
        Assert.Null(chart.Limits.EstablishedAt);
        Assert.Equal(Spc.IndividualsChart.Compute(TestData.InControl).Center, chart.Limits.Center, 12);
        Assert.Equal("out-of-control", chart.Status);
        Assert.Contains(1, chart.Points[^1].Rules);
    }

    [Fact]
    public void Chart_ConstantData_StaysBaselinePending()
    {
        var data = Enumerable.Range(0, 30).Select(i => TestData.M("d", "c", i, 25.0)).ToArray();

        Assert.Equal("baseline-pending", ChartBuilder.Build("d", "c", data, null, 10).Status);
    }

    [Fact]
    public void Chart_InControl_HasNoRuleHits()
    {
        var data = Enumerable.Range(0, 10).Select(i => TestData.M("d", "c", i, TestData.InControl[i])).ToArray();

        var chart = ChartBuilder.Build("d", "c", data, null, 10);

        Assert.Equal("in-control", chart.Status);
        Assert.All(chart.Points, p => Assert.Empty(p.Rules));
    }

    [Theory]
    [InlineData("press-01", true)]
    [InlineData("HR10", true)]
    [InlineData("bore.diameter_mm", true)]
    [InlineData("-lead", false)]
    [InlineData("a b", false)]
    [InlineData("../x", false)]
    [InlineData("", false)]
    [InlineData("<script>", false)]
    [InlineData("press-01\n", false)]
    [InlineData("press-01\r\n", false)]
    [InlineData("press-01\nx", false)]
    public void NameValidation(string name, bool valid) => Assert.Equal(valid, QueryValidation.IsValidName(name));

    [Fact]
    public void NameValidation_RejectsOver100Chars() => Assert.False(QueryValidation.IsValidName(new string('a', 101)));

    [Fact]
    public void NamePattern_MatchesGatewayConfigurationRule() => Assert.Equal(QueryValidation.NamePattern, Gateway.DeviceOptions.NamePattern);

    [Fact]
    public async Task InMemoryStore_RetentionAndWindowSemantics()
    {
        var store = new InMemoryQcStore();
        await store.AddMeasurementsAsync(Enumerable.Range(0, InMemoryQcStore.MaxMeasurementsPerCharacteristic + 5).Select(i => TestData.M("d", "c", i, i)).ToArray(), CancellationToken.None);

        var summary = Assert.Single(await store.ListCharacteristicsAsync("d", CancellationToken.None));
        Assert.Equal(InMemoryQcStore.MaxMeasurementsPerCharacteristic, summary.MeasurementCount);

        var oldest = await store.GetMeasurementsAsync("d", "c", new QueryWindow(null, TestData.T0.AddSeconds(7), 3), CancellationToken.None);
        Assert.Equal(new double[] { 5, 6 }, oldest.Select(m => m.Value)); // 0..4 dropped by retention, 'to' exclusive
        Assert.Empty(await store.GetMeasurementsAsync("x", "c", new QueryWindow(null, null, 10), CancellationToken.None));
    }
}
