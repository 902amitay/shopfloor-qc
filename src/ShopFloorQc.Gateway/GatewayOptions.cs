using System.ComponentModel.DataAnnotations;

namespace ShopFloorQc.Gateway;

/// <summary>Gateway configuration (section "Gateway").</summary>
public sealed class GatewayOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Gateway";

    /// <summary>Devices to poll; each gets its own polling task.</summary>
    public IList<DeviceOptions> Devices { get; } = new List<DeviceOptions>();

    /// <summary>Bounded channel capacity; oldest measurements are dropped when full.</summary>
    [Range(1, 1_000_000)]
    public int ChannelCapacity { get; set; } = 10_000;

    /// <summary>
    /// Number of initial in-control readings per register used to establish frozen individuals-chart
    /// limits (center and MR-bar sigma). Readings after the baseline are tested against those limits.
    /// </summary>
    [Range(8, 10_000)]
    public int SpcBaselineSize { get; set; } = 25;

    /// <summary>
    /// Optional file that receives the overall health status ("Healthy 2026-...") on every health publish (every 15 s),
    /// for container health checks; the gateway has no HTTP endpoint. Unset = no file.
    /// </summary>
    public string? HealthFilePath { get; set; }
}

/// <summary>One Modbus TCP device (slave) to poll.</summary>
public sealed class DeviceOptions
{
    /// <summary>Allowed device and characteristic names (same rule as the Web API route validation).</summary>
    public const string NamePattern = @"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}\z";

    /// <summary>Logical device name, e.g. "press-01": 1-100 letters, digits, '.', '_' or '-' (also used in Web API routes).</summary>
    [Required]
    [RegularExpression(NamePattern, ErrorMessage = "Name must be 1-100 characters: letters, digits, '.', '_' or '-', starting with a letter or digit.")]
    public string Name { get; set; } = string.Empty;

    /// <summary>Host or IP of the device. Keep devices on an isolated OT network segment.</summary>
    [Required]
    public string Host { get; set; } = "127.0.0.1";

    /// <summary>TCP port (Modbus default 502).</summary>
    [Range(1, 65535)]
    public int Port { get; set; } = 502;

    /// <summary>Modbus unit identifier.</summary>
    [Range(0, 255)]
    public int UnitId { get; set; }

    /// <summary>
    /// Register map (characteristic, area, address, data type, scale). When empty, the legacy block
    /// <see cref="StartAddress"/> / <see cref="RegisterCount"/> / <see cref="Scale"/> of int16 holding registers is used.
    /// </summary>
    public IList<RegisterMapOptions> Registers { get; } = new List<RegisterMapOptions>();

    /// <summary>Word order of 32-bit values in <see cref="Registers"/>.</summary>
    public WordOrder WordOrder { get; set; } = WordOrder.HighWordFirst;

    /// <summary>Legacy block: first holding register address (ignored when <see cref="Registers"/> is set).</summary>
    [Range(0, 65535)]
    public int StartAddress { get; set; }

    /// <summary>Legacy block: number of consecutive holding registers to read (ignored when <see cref="Registers"/> is set).</summary>
    [Range(1, 125)]
    public int RegisterCount { get; set; } = 1;

    /// <summary>Legacy block: engineering value = raw * Scale (ignored when <see cref="Registers"/> is set).</summary>
    public double Scale { get; set; } = 0.01;

    /// <summary>Connect and read timeout in milliseconds.</summary>
    [Range(100, 60_000)]
    public int TimeoutMs { get; set; } = 2000;

    /// <summary>Polling interval in milliseconds.</summary>
    [Range(10, 3_600_000)]
    public int PollIntervalMs { get; set; } = 1000;

    /// <summary>
    /// Upper bound for the reconnect backoff in milliseconds. After a failed poll the gateway waits
    /// <see cref="PollIntervalMs"/>, then doubles the wait on every further failure up to this value.
    /// </summary>
    [Range(100, 3_600_000)]
    public int MaxBackoffMs { get; set; } = 30_000;

    /// <summary>
    /// Health: the device is reported unhealthy when no fresh measurement was published for this long.
    /// Default (null): max(5 x <see cref="PollIntervalMs"/>, 10 s).
    /// </summary>
    [Range(100, 86_400_000)]
    public int? StaleAfterMs { get; set; }

    /// <summary>Effective stale threshold used by the health check.</summary>
    public TimeSpan EffectiveStaleAfter => TimeSpan.FromMilliseconds(StaleAfterMs ?? Math.Max(5 * PollIntervalMs, 10_000));

    /// <summary>Register area of <see cref="UpdateCounterAddress"/> when <see cref="Registers"/> is used (legacy block: holding).</summary>
    public RegisterArea UpdateCounterArea { get; set; } = RegisterArea.Holding;

    /// <summary>
    /// Optional address of a device-maintained update counter (a register the device increments, modulo 65536,
    /// every time it refreshes its measurement registers). Must lie inside the polled block
    /// (<see cref="StartAddress"/> .. <see cref="StartAddress"/> + <see cref="RegisterCount"/> - 1) so the counter
    /// and the values arrive in the same Modbus response. When set, the counter register is not published as a
    /// measurement and a poll whose counter equals the previous poll's counter is skipped as a stale repeat.
    /// When null, every poll is published; then keep <see cref="PollIntervalMs"/> at or above the device's
    /// update interval. See docs/STALE-READINGS.md.
    /// </summary>
    [Range(0, 65535)]
    public int? UpdateCounterAddress { get; set; }
}
