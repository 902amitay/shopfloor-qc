using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShopFloorQc.Spc;

namespace ShopFloorQc.Gateway;

/// <summary>
/// Single consumer: keeps a rolling window per (device, register) and evaluates Western Electric rules
/// on the newest point. MVP skeleton: violations are logged; alerting/persistence come in later milestones.
/// </summary>
public sealed partial class SpcMonitorService : BackgroundService
{
    private readonly MeasurementChannel _channel;
    private readonly int _windowSize;
    private readonly ILogger<SpcMonitorService> _logger;
    private readonly Dictionary<(string Device, int Address), Queue<double>> _windows = new();

    /// <summary>Create the service.</summary>
    public SpcMonitorService(MeasurementChannel channel, IOptions<GatewayOptions> options, ILogger<SpcMonitorService> logger)
    {
        ArgumentNullException.ThrowIfNull(options);
        _channel = channel;
        _windowSize = options.Value.SpcWindowSize;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var m in _channel.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                foreach (var violation in Process(m))
                {
                    LogViolation(_logger, violation.Rule, m.Device, m.Address, m.Value);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down
        }
    }

    /// <summary>Add a measurement and return violations completed by it.</summary>
    internal IEnumerable<RuleViolation> Process(Measurement m)
    {
        var key = (m.Device, m.Address);
        if (!_windows.TryGetValue(key, out var window))
        {
            window = new Queue<double>(_windowSize);
            _windows[key] = window;
        }

        window.Enqueue(m.Value);
        if (window.Count > _windowSize)
        {
            window.Dequeue();
        }

        if (window.Count < 8)
        {
            return Array.Empty<RuleViolation>();
        }

        var points = window.ToArray();
        var sigma = Statistics.SampleStdDev(points);
        if (!(sigma > 0))
        {
            return Array.Empty<RuleViolation>();
        }

        var last = points.Length - 1;
        return WesternElectricRules.Evaluate(points, Statistics.Mean(points), sigma).Where(v => v.Index == last).ToList();
    }

    [LoggerMessage(EventId = 2000, Level = LogLevel.Warning, Message = "SPC {Rule} on {Device}:{Address} (value {Value})")]
    private static partial void LogViolation(ILogger logger, WesternElectricRule rule, string device, int address, double value);
}
