namespace ShopFloorQc.Storage.Postgres;

/// <summary>Row of <c>measurements</c>.</summary>
internal sealed class MeasurementEntity
{
    public long Id { get; set; }

    public required string Device { get; set; }

    public required string Characteristic { get; set; }

    public double Value { get; set; }

    public DateTimeOffset Timestamp { get; set; }
}

/// <summary>Row of <c>violations</c>.</summary>
internal sealed class ViolationEntity
{
    public long Id { get; set; }

    public required string Device { get; set; }

    public required string Characteristic { get; set; }

    public short Rule { get; set; }

    public double Value { get; set; }

    public DateTimeOffset Timestamp { get; set; }
}

/// <summary>Row of <c>spc_limits</c> (one per characteristic).</summary>
internal sealed class LimitsEntity
{
    public required string Device { get; set; }

    public required string Characteristic { get; set; }

    public double Center { get; set; }

    public double Sigma { get; set; }

    public double Ucl { get; set; }

    public double Lcl { get; set; }

    public double MrUcl { get; set; }

    public int BaselineSize { get; set; }

    public DateTimeOffset EstablishedAt { get; set; }
}

/// <summary>Row of <c>device_status</c> (one per device).</summary>
internal sealed class DeviceStatusEntity
{
    public required string Device { get; set; }

    public required string State { get; set; }

    public DateTimeOffset? LastSuccess { get; set; }

    public DateTimeOffset? LastFreshUpdate { get; set; }

    public int ConsecutiveFailures { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
