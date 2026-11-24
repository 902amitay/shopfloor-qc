namespace ShopFloorQc.Gateway;

/// <summary>A single scaled register reading.</summary>
public readonly record struct Measurement(string Device, int Address, double Value, DateTimeOffset Timestamp);
