using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ShopFloorQc.Gateway;

/// <summary>
/// Device freshness: a device is healthy when it published a fresh (non-stale) measurement within its
/// <see cref="DeviceOptions.EffectiveStaleAfter"/>. During the first stale period after start, devices that have not
/// answered yet count as healthy (start-up grace). Healthy = all devices fresh, Degraded = some, Unhealthy = none.
/// </summary>
public sealed class DeviceHealthCheck : IHealthCheck
{
    private readonly GatewayOptions _options;
    private readonly DeviceStatusTracker _tracker;
    private readonly TimeProvider _time;

    /// <summary>Create the check.</summary>
    public DeviceHealthCheck(IOptions<GatewayOptions> options, DeviceStatusTracker tracker, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
        _tracker = tracker ?? throw new ArgumentNullException(nameof(tracker));
        _time = time ?? throw new ArgumentNullException(nameof(time));
    }

    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var now = _time.GetUtcNow();
        var data = new Dictionary<string, object>(StringComparer.Ordinal);
        var unhealthy = new List<string>();
        foreach (var device in _options.Devices)
        {
            var s = _tracker.For(device.Name).Snapshot();
            var staleAfter = device.EffectiveStaleAfter;
            var since = s.LastFreshUpdate ?? _tracker.StartedAt;
            var fresh = now - since <= staleAfter;
            var state = fresh ? "fresh" : s.State == DeviceConnectionState.Failing ? "failing" : s.LastSuccess is null ? "no response" : "stale";
            data[device.Name] = $"{state}; state={s.State}; consecutiveFailures={s.ConsecutiveFailures}; lastFresh={s.LastFreshUpdate?.ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? "never"}";
            if (!fresh)
            {
                unhealthy.Add($"{device.Name} ({state})");
            }
        }

        if (unhealthy.Count == 0)
        {
            return Task.FromResult(HealthCheckResult.Healthy($"{_options.Devices.Count} device(s) fresh", data));
        }

        var description = $"No fresh data from: {string.Join(", ", unhealthy)}";
        return Task.FromResult(unhealthy.Count == _options.Devices.Count
            ? HealthCheckResult.Unhealthy(description, data: data)
            : HealthCheckResult.Degraded(description, data: data));
    }
}

/// <summary>Back-pressure: Degraded when the channel is at least 80 % full or measurements were dropped since the last check.</summary>
public sealed class ChannelHealthCheck : IHealthCheck
{
    /// <summary>Fill ratio from which the channel is reported as degraded.</summary>
    public const double DegradedFillRatio = 0.8;

    private readonly MeasurementChannel _channel;
    private long _droppedAtLastCheck;

    /// <summary>Create the check.</summary>
    public ChannelHealthCheck(MeasurementChannel channel) => _channel = channel ?? throw new ArgumentNullException(nameof(channel));

    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var depth = _channel.Depth;
        var dropped = _channel.DroppedCount;
        var newDrops = dropped - Interlocked.Exchange(ref _droppedAtLastCheck, dropped);
        var data = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["depth"] = depth,
            ["capacity"] = _channel.Capacity,
            ["droppedTotal"] = dropped,
            ["droppedSinceLastCheck"] = newDrops,
        };
        if (newDrops > 0 || depth >= _channel.Capacity * DegradedFillRatio)
        {
            return Task.FromResult(HealthCheckResult.Degraded($"Channel depth {depth}/{_channel.Capacity}, {newDrops} dropped since last check", data: data));
        }

        return Task.FromResult(HealthCheckResult.Healthy($"Channel depth {depth}/{_channel.Capacity}", data));
    }
}

/// <summary>
/// Logs the aggregated health report whenever its status changes (Information when it becomes healthy, Warning
/// otherwise). The worker has no HTTP endpoint yet; a /health endpoint arrives with the Web API (M3, #12).
/// </summary>
public sealed partial class HealthStatusLogger : IHealthCheckPublisher
{
    private readonly ILogger<HealthStatusLogger> _logger;
    private HealthStatus? _last;

    /// <summary>Create the publisher.</summary>
    public HealthStatusLogger(ILogger<HealthStatusLogger> logger) => _logger = logger ?? throw new ArgumentNullException(nameof(logger));

    /// <summary>Status of the most recently published report.</summary>
    public HealthStatus? LastStatus => _last;

    /// <inheritdoc />
    public Task PublishAsync(HealthReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (_last == report.Status)
        {
            return Task.CompletedTask;
        }

        _last = report.Status;
        var details = string.Join("; ", report.Entries.Select(e => $"{e.Key}={e.Value.Status} ({e.Value.Description})"));
        if (report.Status == HealthStatus.Healthy)
        {
            LogHealthy(_logger, details);
        }
        else
        {
            LogNotHealthy(_logger, report.Status, details);
        }

        return Task.CompletedTask;
    }

    [LoggerMessage(EventId = 3000, Level = LogLevel.Information, Message = "Gateway health: Healthy. {Details}")]
    private static partial void LogHealthy(ILogger logger, string details);

    [LoggerMessage(EventId = 3001, Level = LogLevel.Warning, Message = "Gateway health: {Status}. {Details}")]
    private static partial void LogNotHealthy(ILogger logger, HealthStatus status, string details);
}

/// <summary>
/// Writes the overall health status and time to <see cref="GatewayOptions.HealthFilePath"/> on every publish
/// (status word only, no details). Written via a temporary file and a rename, so readers never see a partial line.
/// </summary>
public sealed class HealthFilePublisher(IOptions<GatewayOptions> options, TimeProvider time) : IHealthCheckPublisher
{
    /// <inheritdoc />
    public async Task PublishAsync(HealthReport report, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(report);
        var path = options.Value.HealthFilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + ".tmp";
        var line = $"{report.Status} {time.GetUtcNow().ToString("O", System.Globalization.CultureInfo.InvariantCulture)}\n";
        await File.WriteAllTextAsync(temp, line, cancellationToken).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);
    }
}
