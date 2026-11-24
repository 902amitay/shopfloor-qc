using System.Diagnostics.Metrics;
using ShopFloorQc.Gateway;

namespace ShopFloorQc.Gateway.Tests;

public class MeasurementChannelTests
{
    [Fact]
    public void FullChannel_DropsOldest_AndCountsEveryDrop()
    {
        long metric = 0;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == MeasurementChannel.MeterName && instrument.Name == "shopfloorqc.gateway.measurements.dropped")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            foreach (var tag in tags)
            {
                if (tag.Key == "device" && (string?)tag.Value == "drop-test")
                {
                    Interlocked.Add(ref metric, value);
                }
            }
        });
        listener.Start();

        var channel = new MeasurementChannel(2);
        for (var i = 0; i < 5; i++)
        {
            Assert.True(channel.Writer.TryWrite(new Measurement("drop-test", "c0", RegisterArea.Holding, 0, i, DateTimeOffset.UnixEpoch)));
        }

        Assert.Equal(3, channel.DroppedCount);
        Assert.Equal(3, Interlocked.Read(ref metric));
        Assert.True(channel.Reader.TryRead(out var first));
        Assert.True(channel.Reader.TryRead(out var second));
        Assert.Equal(new[] { 3.0, 4.0 }, new[] { first.Value, second.Value });
    }
}
