using Microsoft.Extensions.Logging.Abstractions;
using ShopFloorQc.Gateway;

namespace ShopFloorQc.Gateway.Tests;

public class StaleReadingTests
{
    /// <summary>Returns scripted register blocks, one per read.</summary>
    private sealed class ScriptedReader(params short[][] blocks) : IRegisterReader
    {
        private int _next;

        public Task<ushort[]> ReadRegistersAsync(RegisterArea area, int startAddress, int count, CancellationToken cancellationToken)
            => Task.FromResult(blocks[_next++].Select(v => unchecked((ushort)v)).ToArray());

        public void Dispose()
        {
        }
    }

    private static DeviceOptions Device(int? counterAddress, int start = 10, int count = 3) => new()
    {
        Name = "dev",
        StartAddress = start,
        RegisterCount = count,
        Scale = 0.01,
        UpdateCounterAddress = counterAddress,
    };

    private static async Task<(List<bool> Published, List<Measurement> Measurements, DevicePoller Poller)> PollAll(DeviceOptions device, params short[][] blocks)
    {
        var channel = new MeasurementChannel(1000);
        var poller = new DevicePoller(device, new ScriptedReader(blocks), channel.Writer, TimeProvider.System, NullLogger.Instance);
        var published = new List<bool>();
        foreach (var _ in blocks)
        {
            published.Add(await poller.PollOnceAsync(CancellationToken.None));
        }

        var measurements = new List<Measurement>();
        while (channel.Reader.TryRead(out var m))
        {
            measurements.Add(m);
        }

        return (published, measurements, poller);
    }

    [Fact]
    public async Task UnchangedCounter_SkipsStalePoll_AndCounterIsNotPublished()
    {
        // Block = [counter, v1, v2] at addresses 10..12; the device updates once per two polls.
        var (published, measurements, poller) = await PollAll(
            Device(counterAddress: 10),
            new short[] { 7, 2500, 2600 },
            new short[] { 7, 2500, 2600 },
            new short[] { 8, 2501, 2601 },
            new short[] { 8, 2501, 2601 });

        Assert.Equal(new[] { true, false, true, false }, published);
        Assert.Equal(new[] { 11, 12, 11, 12 }, measurements.Select(m => m.Address));
        Assert.Equal(new[] { 25.00, 26.00, 25.01, 26.01 }, measurements.Select(m => Math.Round(m.Value, 6)));
        Assert.Equal(2, poller.StalePollsSkipped);
        Assert.Equal(0, poller.DeviceUpdatesMissed);
    }

    [Fact]
    public async Task IdenticalValuesWithNewCounter_AreGenuineReadings_AndPublished()
    {
        // A real process can legitimately repeat a value; only the counter decides staleness.
        var (published, measurements, _) = await PollAll(
            Device(counterAddress: 10, count: 2),
            new short[] { 1, 2500 },
            new short[] { 2, 2500 },
            new short[] { 3, 2500 });

        Assert.All(published, Assert.True);
        Assert.Equal(3, measurements.Count);
    }

    [Fact]
    public async Task CounterWrapsAround_IsANewUpdate()
    {
        var (published, _, poller) = await PollAll(
            Device(counterAddress: 10, count: 2),
            new short[] { unchecked((short)0xFFFF), 1 },
            new short[] { 0, 2 });

        Assert.Equal(new[] { true, true }, published);
        Assert.Equal(0, poller.DeviceUpdatesMissed);
    }

    [Fact]
    public async Task CounterJumpsForward_CountsMissedUpdates()
    {
        var (published, _, poller) = await PollAll(
            Device(counterAddress: 10, count: 2),
            new short[] { 100, 1 },
            new short[] { 104, 2 });

        Assert.Equal(new[] { true, true }, published);
        Assert.Equal(3, poller.DeviceUpdatesMissed);
    }

    [Fact]
    public async Task CounterJumpsBack_TreatedAsDeviceRestart_NotMissedUpdates()
    {
        var (published, _, poller) = await PollAll(
            Device(counterAddress: 10, count: 2),
            new short[] { 5000, 1 },
            new short[] { 1, 2 });

        Assert.Equal(new[] { true, true }, published);
        Assert.Equal(0, poller.DeviceUpdatesMissed);
    }

    [Fact]
    public async Task CounterInMiddleOfBlock_IsExcluded()
    {
        var (_, measurements, _) = await PollAll(Device(counterAddress: 11), new short[] { 100, 9, 300 });

        Assert.Equal(new[] { 10, 12 }, measurements.Select(m => m.Address));
    }

    [Fact]
    public async Task WithoutCounter_EveryPollIsPublished()
    {
        var (published, measurements, poller) = await PollAll(
            Device(counterAddress: null, count: 1),
            new short[] { 2500 },
            new short[] { 2500 });

        Assert.Equal(new[] { true, true }, published);
        Assert.Equal(2, measurements.Count);
        Assert.Equal(0, poller.StalePollsSkipped);
    }

    [Fact]
    public async Task WrongBlockLength_Throws()
    {
        var channel = new MeasurementChannel(10);
        var poller = new DevicePoller(Device(counterAddress: 10), new ScriptedReader(new short[] { 1 }), channel.Writer, TimeProvider.System, NullLogger.Instance);

        await Assert.ThrowsAsync<InvalidDataException>(() => poller.PollOnceAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData(9)]
    [InlineData(13)]
    public void Validator_RejectsCounterOutsideBlock(int counterAddress)
    {
        var options = new GatewayOptions();
        options.Devices.Add(Device(counterAddress));

        var result = new GatewayOptionsValidator().Validate(null, options);

        Assert.Contains(result.Failures!, f => f.Contains("UpdateCounterAddress", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_RejectsCounterAsOnlyRegister_AndAcceptsValidCounter()
    {
        var bad = new GatewayOptions();
        bad.Devices.Add(Device(counterAddress: 10, count: 1));
        Assert.Contains(new GatewayOptionsValidator().Validate(null, bad).Failures!, f => f.Contains("RegisterCount >= 2", StringComparison.Ordinal));

        var good = new GatewayOptions();
        good.Devices.Add(Device(counterAddress: 12));
        Assert.True(new GatewayOptionsValidator().Validate(null, good).Succeeded);
    }

    [Fact]
    public void Validator_RejectsBlockPastLastAddress()
    {
        var options = new GatewayOptions();
        options.Devices.Add(new DeviceOptions { Name = "d", StartAddress = 65535, RegisterCount = 2 });

        Assert.Contains(new GatewayOptionsValidator().Validate(null, options).Failures!, f => f.Contains("65536", StringComparison.Ordinal));
    }

    [Fact]
    public async Task FrozenCounter_KeepsSkipping_AndRecoversOnNextUpdate()
    {
        var blocks = Enumerable.Repeat(new short[] { 1, 2500 }, DevicePoller.FrozenCounterWarningPolls + 2)
            .Append(new short[] { 2, 2510 })
            .ToArray();
        var (published, measurements, poller) = await PollAll(Device(counterAddress: 10, count: 2), blocks);

        Assert.Equal(2, published.Count(p => p));
        Assert.Equal(DevicePoller.FrozenCounterWarningPolls + 1, poller.StalePollsSkipped);
        Assert.Equal(25.10, measurements[^1].Value, 6);
    }
}
