using ShopFloorQc.Gateway;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace ShopFloorQc.Gateway.Tests;

public class PlausibilityTests
{
    private sealed class FixedReader : IRegisterReader
    {
        public Task<ushort[]> ReadRegistersAsync(RegisterArea area, int startAddress, int count, CancellationToken cancellationToken)
            => Task.FromResult(new ushort[] { 20 });

        public void Dispose() { }
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<int> Events { get; } = new();
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => Events.Add(eventId.Id);
    }

    [Fact]
    public async Task RepeatedInvalidReadings_AreCountedButWarningsAreThrottled()
    {
        var time = new FakeTimeProvider(DateTimeOffset.UnixEpoch);
        var logger = new RecordingLogger();
        var device = new DeviceOptions { Name = "test" };
        device.Registers.Add(new RegisterMapOptions { Characteristic = "temperature", Max = 10 });
        var channel = new MeasurementChannel(10);
        var poller = new DevicePoller(device, new FixedReader(), channel.Writer, time, logger);
        await poller.PollOnceAsync(CancellationToken.None);
        await poller.PollOnceAsync(CancellationToken.None);
        time.Advance(TimeSpan.FromMinutes(1));
        await poller.PollOnceAsync(CancellationToken.None);
        Assert.Equal(3, poller.ImplausibleValues);
        Assert.Equal(new[] { 1006, 1006 }, logger.Events);
        Assert.False(channel.Reader.TryRead(out _));
    }

    [Theory]
    [InlineData(null, null, 1000d, true)]
    [InlineData(0d, 10d, 0d, true)]
    [InlineData(0d, 10d, 10d, true)]
    [InlineData(0d, 10d, -0.01d, false)]
    [InlineData(0d, 10d, 10.01d, false)]
    [InlineData(null, 10d, -100d, true)]
    [InlineData(0d, null, 100d, true)]
    [InlineData(null, null, double.NaN, false)]
    [InlineData(null, null, double.PositiveInfinity, false)]
    public void Bounds_AreOptionalInclusiveAndFinite(double? min, double? max, double value, bool expected)
    {
        var map = new RegisterMapOptions { Min = min, Max = max };
        Assert.Equal(expected, map.IsPlausible(value));
    }

    [Theory]
    [InlineData(1d, 1d)]
    [InlineData(2d, 1d)]
    [InlineData(double.NaN, 1d)]
    [InlineData(0d, double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity, null)]
    public void Validator_RejectsInvalidBounds(double? min, double? max)
    {
        var options = new GatewayOptions();
        var device = new DeviceOptions { Name = "press-01" };
        device.Registers.Add(new RegisterMapOptions { Characteristic = "temperature", Min = min, Max = max });
        options.Devices.Add(device);
        Assert.Contains(new GatewayOptionsValidator().Validate(null, options).Failures!,
            f => f.Contains("Min and Max must be finite", StringComparison.Ordinal));
    }

    [Fact]
    public void Validator_AcceptsOneSidedAndAbsentBounds()
    {
        var options = new GatewayOptions();
        var device = new DeviceOptions { Name = "press-01" };
        device.Registers.Add(new RegisterMapOptions { Characteristic = "a", Address = 0, Min = 0 });
        device.Registers.Add(new RegisterMapOptions { Characteristic = "b", Address = 1, Max = 100 });
        device.Registers.Add(new RegisterMapOptions { Characteristic = "c", Address = 2 });
        options.Devices.Add(device);
        Assert.True(new GatewayOptionsValidator().Validate(null, options).Succeeded);
    }
}
