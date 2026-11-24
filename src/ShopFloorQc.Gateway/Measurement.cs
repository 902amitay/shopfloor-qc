namespace ShopFloorQc.Gateway;

/// <summary>A single decoded and scaled reading of one characteristic.</summary>
/// <param name="Device">Device name.</param>
/// <param name="Characteristic">Characteristic name (unique per device); SPC state is kept per (device, characteristic).</param>
/// <param name="Area">Register table the value was read from.</param>
/// <param name="Address">Address of the (first) register.</param>
/// <param name="Value">Engineering value (raw * scale + offset).</param>
/// <param name="Timestamp">Gateway time of the poll that produced the value.</param>
public readonly record struct Measurement(string Device, string Characteristic, RegisterArea Area, int Address, double Value, DateTimeOffset Timestamp);
