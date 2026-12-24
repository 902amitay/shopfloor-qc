using System.ComponentModel.DataAnnotations;
using Microsoft.Extensions.Options;

namespace ShopFloorQc.Api;

/// <summary>
/// Specification limits (LSL/USL) per characteristic for the capability table (section "Capability").
/// Specification limits are engineering requirements, so they are configuration, not measured data.
/// </summary>
public sealed class CapabilityOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Capability";

    /// <summary>Number of most recent measurements used to compute the sample mean and standard deviation.</summary>
    [Range(2, 5000)]
    public int SampleSize { get; set; } = 500;

    /// <summary>Configured specification limits, one entry per characteristic.</summary>
    public List<SpecificationLimitOptions> Specifications { get; set; } = [];
}

/// <summary>Specification limits of one characteristic.</summary>
public sealed class SpecificationLimitOptions
{
    /// <summary>Device name.</summary>
    [Required]
    public string Device { get; set; } = string.Empty;

    /// <summary>Characteristic name.</summary>
    [Required]
    public string Characteristic { get; set; } = string.Empty;

    /// <summary>Lower specification limit.</summary>
    public double Lsl { get; set; }

    /// <summary>Upper specification limit.</summary>
    public double Usl { get; set; }
}

/// <summary>Checks names, finite limits, LSL &lt; USL and unique device/characteristic pairs.</summary>
public sealed class CapabilityOptionsValidator : IValidateOptions<CapabilityOptions>
{
    /// <inheritdoc />
    public ValidateOptionsResult Validate(string? name, CapabilityOptions options)
    {
        var failures = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < options.Specifications.Count; i++)
        {
            var spec = options.Specifications[i];
            var prefix = $"{CapabilityOptions.SectionName}:Specifications:{i}";
            if (!QueryValidation.IsValidName(spec.Device))
            {
                failures.Add($"{prefix}:Device is missing or not a valid device name.");
            }

            if (!QueryValidation.IsValidName(spec.Characteristic))
            {
                failures.Add($"{prefix}:Characteristic is missing or not a valid characteristic name.");
            }

            if (!double.IsFinite(spec.Lsl) || !double.IsFinite(spec.Usl) || !(spec.Usl > spec.Lsl))
            {
                failures.Add($"{prefix}: USL must be a finite number greater than LSL.");
            }

            if (!seen.Add($"{spec.Device}\u001f{spec.Characteristic}"))
            {
                failures.Add($"{prefix}: duplicate specification for '{spec.Device}' / '{spec.Characteristic}'.");
            }
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
