using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ShopFloorQc.Gateway;

/// <summary>
/// Validates <see cref="GatewayOptions"/> including every nested <see cref="DeviceOptions"/>
/// (DataAnnotations on nested collection items are not validated by ValidateDataAnnotations).
/// </summary>
public sealed class GatewayOptionsValidator : IValidateOptions<GatewayOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, GatewayOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var failures = new List<string>();
        Check(options, "Gateway", failures);

        if (options.Devices.Count == 0)
        {
            failures.Add("Gateway: at least one device must be configured.");
        }

        for (var i = 0; i < options.Devices.Count; i++)
        {
            Check(options.Devices[i], $"Gateway:Devices:{i}", failures);
        }

        foreach (var duplicate in options.Devices.GroupBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            failures.Add($"Gateway: duplicate device name '{duplicate.Key}'.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void Check(object instance, string path, List<string> failures)
    {
        var results = new List<ValidationResult>();
        if (!Validator.TryValidateObject(instance, new ValidationContext(instance), results, validateAllProperties: true))
        {
            failures.AddRange(results.Select(r => $"{path}: {r.ErrorMessage}"));
        }

        if (instance is not DeviceOptions device)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(device.Name))
        {
            failures.Add($"{path}: Name must not be blank.");
        }

        if (device.Registers.Count == 0)
        {
            CheckLegacyBlock(device, path, failures);
        }
        else
        {
            CheckRegisterMap(device, path, failures);
        }
    }

    private static void CheckLegacyBlock(DeviceOptions device, string path, List<string> failures)
    {
        if (device.StartAddress + device.RegisterCount > 65536)
        {
            failures.Add($"{path}: StartAddress + RegisterCount must not exceed 65536.");
        }

        if (device.UpdateCounterAddress is int counter)
        {
            if (counter < device.StartAddress || counter >= device.StartAddress + device.RegisterCount)
            {
                failures.Add($"{path}: UpdateCounterAddress {counter} must lie inside the polled block {device.StartAddress}..{device.StartAddress + device.RegisterCount - 1}.");
            }
            else if (device.RegisterCount < 2)
            {
                failures.Add($"{path}: UpdateCounterAddress requires RegisterCount >= 2 (the counter plus at least one measurement register).");
            }
        }
    }

    private static void CheckRegisterMap(DeviceOptions device, string path, List<string> failures)
    {
        for (var i = 0; i < device.Registers.Count; i++)
        {
            var map = device.Registers[i];
            var mapPath = $"{path}:Registers:{i}";
            Check(map, mapPath, failures);
            if (string.IsNullOrWhiteSpace(map.Characteristic))
            {
                failures.Add($"{mapPath}: Characteristic must not be blank.");
            }

            if (map.Address + map.Width > 65536)
            {
                failures.Add($"{mapPath}: {map.DataType} at address {map.Address} runs past address 65535.");
            }

            if (!double.IsFinite(map.Scale) || map.Scale == 0 || !double.IsFinite(map.Offset))
            {
                failures.Add($"{mapPath}: Scale must be finite and non-zero, Offset must be finite.");
            }

            if ((map.Min is double min && !double.IsFinite(min))
                || (map.Max is double max && !double.IsFinite(max))
                || (map.Min is double lower && map.Max is double upper && lower >= upper))
            {
                failures.Add($"{mapPath}: Min and Max must be finite when set, and Min must be less than Max.");
            }

            if (!Enum.IsDefined(map.Area) || !Enum.IsDefined(map.DataType))
            {
                failures.Add($"{mapPath}: unknown Area or DataType.");
            }
        }

        foreach (var duplicate in device.Registers.GroupBy(r => r.Characteristic, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            failures.Add($"{path}: duplicate characteristic '{duplicate.Key}'.");
        }

        var occupied = new Dictionary<(RegisterArea, int), string>();
        void Claim(RegisterArea area, int address, int width, string owner)
        {
            for (var a = address; a < address + width; a++)
            {
                if (!occupied.TryAdd((area, a), owner))
                {
                    failures.Add($"{path}: {area} register {a} is used by both '{occupied[(area, a)]}' and '{owner}'.");
                }
            }
        }

        foreach (var map in device.Registers)
        {
            Claim(map.Area, map.Address, map.Width, map.Characteristic);
        }

        if (device.UpdateCounterAddress is int counter)
        {
            Claim(device.UpdateCounterArea, counter, 1, "update counter");
        }
    }
}
