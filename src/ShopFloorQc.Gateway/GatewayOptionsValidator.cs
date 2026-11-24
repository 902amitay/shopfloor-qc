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
}
