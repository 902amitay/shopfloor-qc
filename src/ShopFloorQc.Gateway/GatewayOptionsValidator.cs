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

        if (instance is DeviceOptions device && string.IsNullOrWhiteSpace(device.Name))
        {
            failures.Add($"{path}: Name must not be blank.");
        }
    }
}
