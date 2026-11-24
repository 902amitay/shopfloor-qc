using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ShopFloorQc.Spc;
using ShopFloorQc.Storage;

namespace ShopFloorQc.Gateway;

/// <summary>
/// Single consumer of the measurement channel. Per (device, characteristic) it runs a two-phase individuals chart:
/// <list type="number">
/// <item>Baseline (Phase I): the first <see cref="GatewayOptions.SpcBaselineSize"/> readings establish frozen
/// limits (center = mean, sigma = MR-bar / 1.128). A zero-variation baseline is not accepted; the window slides
/// until it shows variation.</item>
/// <item>Monitoring (Phase II): each new reading is tested with Western Electric rules 1-4 against the frozen
/// limits, using the most recent post-baseline readings. The tested point never influences its own limits,
/// so outliers and sustained shifts cannot mask themselves.</item>
/// </list>
/// Violations are logged. When a store is configured, measurements, violations and frozen limits are also queued
/// for <see cref="PersistenceService"/> (non-blocking). Alerting and re-baselining come in later milestones.
/// </summary>
public sealed partial class SpcMonitorService : BackgroundService
{
    private const int RuleHistory = 8; // longest Western Electric pattern (rule 4)

    private readonly MeasurementChannel _channel;
    private readonly int _baselineSize;
    private readonly ILogger<SpcMonitorService> _logger;
    private readonly PersistenceBuffer? _persistence;
    private readonly Dictionary<(string Device, string Characteristic), CharacteristicState> _states = new();

    /// <summary>Create the service.</summary>
    public SpcMonitorService(MeasurementChannel channel, IOptions<GatewayOptions> options, ILogger<SpcMonitorService> logger)
        : this(channel, options, logger, null)
    {
    }

    /// <summary>Create the service; <paramref name="persistence"/> is null when no store is configured.</summary>
    public SpcMonitorService(MeasurementChannel channel, IOptions<GatewayOptions> options, ILogger<SpcMonitorService> logger, PersistenceBuffer? persistence)
    {
        _persistence = persistence;
        ArgumentNullException.ThrowIfNull(options);
        _channel = channel;
        _baselineSize = options.Value.SpcBaselineSize;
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
                    LogViolation(_logger, violation.Rule, m.Device, m.Characteristic, m.Value);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // shutting down
        }
    }

    /// <summary>
    /// Add a measurement and return the violations completed by it. <see cref="RuleViolation.Index"/> is the
    /// 0-based sequence number of the measurement for its (device, characteristic), baseline readings included.
    /// </summary>
    internal IReadOnlyList<RuleViolation> Process(Measurement m)
    {
        var key = (m.Device, m.Characteristic);
        if (!_states.TryGetValue(key, out var state))
        {
            state = new CharacteristicState();
            _states[key] = state;
        }

        var sequence = state.Count++;
        _persistence?.Enqueue(new MeasurementRecord(m.Device, m.Characteristic, m.Value, m.Timestamp));
        if (state.Limits is null)
        {
            state.Baseline.Add(m.Value);
            if (state.Baseline.Count >= _baselineSize)
            {
                var limits = IndividualsChart.Compute(state.Baseline);
                if (limits.Sigma > 0)
                {
                    state.Limits = limits;
                    state.Baseline.Clear();
                    _persistence?.Enqueue(new LimitsRecord(m.Device, m.Characteristic, limits.Center, limits.Sigma, limits.Ucl, limits.Lcl, limits.MrUcl, _baselineSize, m.Timestamp));
                    LogBaseline(_logger, m.Device, m.Characteristic, limits.Center, limits.Sigma);
                }
                else
                {
                    state.Baseline.RemoveAt(0);
                }
            }

            return Array.Empty<RuleViolation>();
        }

        state.Recent.Enqueue(m.Value);
        if (state.Recent.Count > RuleHistory)
        {
            state.Recent.Dequeue();
        }

        var points = state.Recent.ToArray();
        var last = points.Length - 1;
        var violations = WesternElectricRules.Evaluate(points, state.Limits.Center, state.Limits.Sigma)
            .Where(v => v.Index == last)
            .Select(v => v with { Index = sequence })
            .ToList();
        foreach (var v in violations)
        {
            _persistence?.Enqueue(new ViolationRecord(m.Device, m.Characteristic, (int)v.Rule, m.Value, m.Timestamp));
        }

        return violations;
    }

    /// <summary>Frozen limits for a characteristic, or null while the baseline is still being collected.</summary>
    internal IndividualsLimits? GetLimits(string device, string characteristic)
        => _states.TryGetValue((device, characteristic), out var state) ? state.Limits : null;

    [LoggerMessage(EventId = 2000, Level = LogLevel.Warning, Message = "SPC {Rule} on {Device}/{Characteristic} (value {Value})")]
    private static partial void LogViolation(ILogger logger, WesternElectricRule rule, string device, string characteristic, double value);

    [LoggerMessage(EventId = 2001, Level = LogLevel.Information, Message = "SPC baseline established for {Device}/{Characteristic}: center {Center}, sigma {Sigma}")]
    private static partial void LogBaseline(ILogger logger, string device, string characteristic, double center, double sigma);

    private sealed class CharacteristicState
    {
        public List<double> Baseline { get; } = new();

        public Queue<double> Recent { get; } = new(RuleHistory + 1);

        public IndividualsLimits? Limits { get; set; }

        public int Count { get; set; }
    }
}
