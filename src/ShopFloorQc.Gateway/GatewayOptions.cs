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

    /// <summary>Rolling window size used by the SPC monitor per register.</summary>
    [Range(8, 10_000)]
    public int SpcWindowSize { get; set; } = 25;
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

    /// <summary>Polling interval in milliseconds.</summary>
    [Range(10, 3_600_000)]
    public int PollIntervalMs { get; set; } = 1000;
}
