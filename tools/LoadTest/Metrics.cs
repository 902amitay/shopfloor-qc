using System.Diagnostics;
using System.Diagnostics.Metrics;
using ShopFloorQc.Gateway;

namespace ShopFloorQc.LoadTest;

/// <summary>Collects gateway measurements and process resource samples for one load-test run.</summary>
public sealed class GatewayMetrics : IDisposable
{
    private const int DurationCapacity = 65_536;
    private const string PollDurationName = "shopfloorqc.gateway.poll.duration";
    private const string PollErrorsName = "shopfloorqc.gateway.poll.errors";
    private const string DroppedName = "shopfloorqc.gateway.measurements.dropped";

    private readonly MeterListener _listener = new();
    private readonly Process _process = Process.GetCurrentProcess();
    private readonly object _gate = new();
    private readonly object _sampleGate = new();
    private readonly Durations _ok = new();
    private readonly Durations _stale = new();
    private readonly Durations _error = new();
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly TimeSpan _initialCpuTime;
    private long _pollErrors;
    private long _measurementsDropped;
    private int? _channelDepth;
    private int? _peakSampledChannelDepth;
    private int? _connectedDevices;
    private int _resourceSamples;
    private double _processCpuSeconds;
    private double? _meanProcessCpuPercent;
    private long _peakWorkingSetBytes;

    public GatewayMetrics()
    {
        _initialCpuTime = _process.TotalProcessorTime;
        _listener.InstrumentPublished = static (instrument, listener) =>
        {
            if (instrument.Meter.Name == GatewayTelemetry.MeterName &&
                instrument.Name is PollDurationName or PollErrorsName or DroppedName or
                    GatewayTelemetry.ChannelDepthGauge or GatewayTelemetry.DevicesConnectedGauge)
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<double>(RecordDuration);
        _listener.SetMeasurementEventCallback<long>(RecordCounter);
        _listener.SetMeasurementEventCallback<int>(RecordGauge);
        _listener.Start();
    }

    /// <summary>Reads observable gauges and records a resource sample from the current process.</summary>
    public void Sample()
    {
        lock (_sampleGate)
        {
            _listener.RecordObservableInstruments();
            _process.Refresh();
            var cpuSeconds = (_process.TotalProcessorTime - _initialCpuTime).TotalSeconds;
            var elapsedSeconds = Stopwatch.GetElapsedTime(_started).TotalSeconds;
            var peakWorkingSetBytes = _process.PeakWorkingSet64;

            lock (_gate)
            {
                _resourceSamples++;
                _processCpuSeconds = cpuSeconds;
                _meanProcessCpuPercent = elapsedSeconds > 0
                    ? 100 * cpuSeconds / (elapsedSeconds * Environment.ProcessorCount)
                    : null;
                _peakWorkingSetBytes = Math.Max(_peakWorkingSetBytes, peakWorkingSetBytes);
            }
        }
    }

    /// <summary>Returns a point-in-time copy suitable for JSON serialization.</summary>
    public object Snapshot()
    {
        lock (_sampleGate)
        lock (_gate)
        {
            return new
            {
                PollDurationMilliseconds = new { Ok = _ok.Snapshot(), Stale = _stale.Snapshot(), Error = _error.Snapshot() },
                PollErrors = _pollErrors,
                MeasurementsDropped = _measurementsDropped,
                ChannelDepth = _channelDepth,
                PeakSampledChannelDepth = _peakSampledChannelDepth,
                ConnectedDevices = _connectedDevices,
                ResourceSamples = _resourceSamples,
                ProcessCpuSeconds = _processCpuSeconds,
                MeanProcessCpuPercent = _meanProcessCpuPercent,
                PeakWorkingSetBytes = _peakWorkingSetBytes
            };
        }
    }

    public void Dispose()
    {
        lock (_sampleGate)
        {
            _listener.Dispose();
            _process.Dispose();
        }
    }

    private void RecordDuration(Instrument instrument, double seconds, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
    {
        foreach (var tag in tags)
        {
            if (tag.Key != "outcome")
                continue;

            var durations = tag.Value switch
            {
                "ok" => _ok,
                "stale" => _stale,
                "error" => _error,
                _ => null
            };

            lock (_gate)
            {
                durations?.Add(seconds * 1000);
            }

            return;
        }
    }

    private void RecordCounter(Instrument instrument, long count, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
    {
        lock (_gate)
        {
            if (instrument.Name == PollErrorsName)
                _pollErrors += count;
            else if (instrument.Name == DroppedName)
                _measurementsDropped += count;
        }
    }

    private void RecordGauge(Instrument instrument, int value, ReadOnlySpan<KeyValuePair<string, object?>> tags, object? state)
    {
        lock (_gate)
        {
            if (instrument.Name == GatewayTelemetry.ChannelDepthGauge)
            {
                _channelDepth = value;
                _peakSampledChannelDepth = Math.Max(_peakSampledChannelDepth ?? value, value);
            }
            else if (instrument.Name == GatewayTelemetry.DevicesConnectedGauge)
            {
                _connectedDevices = value;
            }
        }
    }

    private sealed class Durations
    {
        private readonly double[] _recent = new double[DurationCapacity];
        private long _count;
        private double _sum;
        private double _max;

        public void Add(double milliseconds)
        {
            _recent[_count % DurationCapacity] = milliseconds;
            _count++;
            _sum += milliseconds;
            _max = Math.Max(_max, milliseconds);
        }

        public object Snapshot()
        {
            var sorted = _recent.AsSpan(0, (int)Math.Min(_count, DurationCapacity)).ToArray();
            Array.Sort(sorted);
            return new
            {
                Count = _count,
                PercentileSampleCount = sorted.Length,
                Mean = _count == 0 ? (double?)null : _sum / _count,
                P50 = Percentile(sorted, 0.50),
                P95 = Percentile(sorted, 0.95),
                P99 = Percentile(sorted, 0.99),
                Max = _count == 0 ? (double?)null : _max
            };
        }

        private static double? Percentile(double[] sorted, double percentile) =>
            sorted.Length == 0 ? null : sorted[(int)Math.Ceiling(sorted.Length * percentile) - 1];
    }
}
