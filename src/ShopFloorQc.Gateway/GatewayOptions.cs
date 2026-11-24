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
}

/// <summary>One Modbus TCP device (slave) to poll.</summary>
public sealed class DeviceOptions
{
    /// <summary>Logical device name, e.g. "press-01".</summary>
    [Required]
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

    /// <summary>First holding register address.</summary>
    [Range(0, 65535)]
    public int StartAddress { get; set; }

    /// <summary>Number of consecutive holding registers to read.</summary>
    [Range(1, 125)]
    public int RegisterCount { get; set; } = 1;

    /// <summary>Engineering value = raw * Scale.</summary>
    public double Scale { get; set; } = 0.01;

    /// <summary>Connect and read timeout in milliseconds.</summary>
    [Range(100, 60_000)]
    public int TimeoutMs { get; set; } = 2000;

    /// <summary>Polling interval in milliseconds.</summary>
    [Range(10, 3_600_000)]
    public int PollIntervalMs { get; set; } = 1000;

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
