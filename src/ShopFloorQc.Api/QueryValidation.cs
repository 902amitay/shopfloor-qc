using System.Text.RegularExpressions;
using ShopFloorQc.Storage;

namespace ShopFloorQc.Api;

/// <summary>Validation of route and query input. Failures become RFC 9457 validation problem responses.</summary>
public static partial class QueryValidation
{
    /// <summary>Maximum page size for measurement and chart queries.</summary>
    public const int MaxMeasurementLimit = 5000;

    /// <summary>Maximum page size for violation queries.</summary>
    public const int MaxViolationLimit = 1000;

    /// <summary>Maximum page size for alert queries (same as <see cref="MaxViolationLimit"/>).</summary>
    public const int MaxAlertLimit = 1000;

    /// <summary>
    /// Allowed device and characteristic names (same rule as the gateway configuration validator). Anchored with
    /// <c>\z</c>, not <c>$</c>: in .NET <c>$</c> also matches before a trailing newline.
    /// </summary>
    public const string NamePattern = @"^[A-Za-z0-9][A-Za-z0-9._-]{0,99}\z";

    [GeneratedRegex(NamePattern, RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex NameRegex();

    /// <summary>True when <paramref name="value"/> is a valid device or characteristic name.</summary>
    public static bool IsValidName(string? value) => value is not null && NameRegex().IsMatch(value);

    /// <summary>Collects field errors.</summary>
    public sealed class Errors
    {
        private readonly Dictionary<string, string[]> _errors = new(StringComparer.Ordinal);

        /// <summary>True when no error was added.</summary>
        public bool IsValid => _errors.Count == 0;

        /// <summary>Errors in the shape expected by <c>TypedResults.ValidationProblem</c>.</summary>
        public IDictionary<string, string[]> AsDictionary() => _errors;

        /// <summary>Add an error for a field.</summary>
        public void Add(string field, string message) =>
            _errors[field] = _errors.TryGetValue(field, out var existing) ? [.. existing, message] : [message];

        /// <summary>Validate a name.</summary>
        public Errors Name(string field, string? value, bool required)
        {
            if (value is null)
            {
                if (required)
                {
                    Add(field, "Required.");
                }
            }
            else if (!IsValidName(value))
            {
                Add(field, "Must be 1-100 characters: letters, digits, '.', '_' or '-', starting with a letter or digit.");
            }

            return this;
        }

        /// <summary>Validate a window and return it (limit defaulted when null).</summary>
        public QueryWindow Window(DateTimeOffset? from, DateTimeOffset? to, int? limit, int defaultLimit, int maxLimit)
        {
            if (from is not null && to is not null && from >= to)
            {
                Add("from", "'from' must be earlier than 'to'.");
            }

            var effective = limit ?? defaultLimit;
            if (effective < 1 || effective > maxLimit)
            {
                Add("limit", $"Must be between 1 and {maxLimit}.");
            }

            return new QueryWindow(from, to, effective);
        }
    }
}
