using System.ComponentModel.DataAnnotations;

namespace ShopFloorQc.Gateway;

/// <summary>Modbus register table a value is read from.</summary>
public enum RegisterArea
{
    /// <summary>Holding registers, function code 03.</summary>
    Holding,

    /// <summary>Input registers (read-only on the device), function code 04.</summary>
    Input,
}

/// <summary>How the raw register words of one value are interpreted.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1720:Identifier contains type name", Justification = "Names are the Modbus data type names used in configuration files.")]
public enum RegisterDataType
{
    /// <summary>One register, signed 16-bit.</summary>
    Int16,

    /// <summary>One register, unsigned 16-bit.</summary>
    UInt16,

    /// <summary>Two consecutive registers, IEEE 754 single precision.</summary>
    Float32,
}

/// <summary>Order of the two registers of a 32-bit value. Bytes inside each register are big-endian (Modbus).</summary>
public enum WordOrder
{
    /// <summary>High word at the lower address ("ABCD", the Modbus convention and the default).</summary>
    HighWordFirst,

    /// <summary>Low word at the lower address ("CDAB", word-swapped; common on some PLCs).</summary>
    LowWordFirst,
}

/// <summary>One mapped value (characteristic) of a device: where it lives and how to scale it.</summary>
public sealed class RegisterMapOptions
{
    /// <summary>Characteristic name, unique per device, e.g. "bore-diameter-mm". Used as the SPC key.</summary>
    [Required]
    [StringLength(100, MinimumLength = 1)]
    [RegularExpression(DeviceOptions.NamePattern, ErrorMessage = "Characteristic must be 1-100 characters: letters, digits, '.', '_' or '-', starting with a letter or digit.")]
    public string Characteristic { get; set; } = string.Empty;

    /// <summary>Register table (FC03 holding or FC04 input).</summary>
    public RegisterArea Area { get; set; } = RegisterArea.Holding;

    /// <summary>Address of the (first) register, 0-based.</summary>
    [Range(0, 65535)]
    public int Address { get; set; }

    /// <summary>Data type of the raw value.</summary>
    public RegisterDataType DataType { get; set; } = RegisterDataType.Int16;

    /// <summary>Engineering value = raw * Scale + Offset.</summary>
    public double Scale { get; set; } = 1.0;

    /// <summary>Engineering value = raw * Scale + Offset.</summary>
    public double Offset { get; set; }

    /// <summary>Optional inclusive lower plausibility bound in engineering units.</summary>
    public double? Min { get; set; }

    /// <summary>Optional inclusive upper plausibility bound in engineering units.</summary>
    public double? Max { get; set; }

    /// <summary>Whether a finite engineering value is within the configured bounds.</summary>
    public bool IsPlausible(double value) => double.IsFinite(value)
        && (Min is null || value >= Min.Value)
        && (Max is null || value <= Max.Value);

    /// <summary>Number of registers occupied by the value.</summary>
    public int Width => DataType == RegisterDataType.Float32 ? 2 : 1;
}

/// <summary>Decodes raw register words into engineering values.</summary>
public static class RegisterDecoder
{
    /// <summary>Decode <paramref name="words"/> (exactly <see cref="RegisterMapOptions.Width"/> registers) and apply scale/offset.</summary>
    public static double Decode(ReadOnlySpan<ushort> words, RegisterMapOptions map, WordOrder wordOrder)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (words.Length != map.Width)
        {
            throw new ArgumentException($"Expected {map.Width} register(s) for {map.DataType}, got {words.Length}.", nameof(words));
        }

        double raw = map.DataType switch
        {
            RegisterDataType.Int16 => unchecked((short)words[0]),
            RegisterDataType.UInt16 => words[0],
            RegisterDataType.Float32 => BitConverter.Int32BitsToSingle(wordOrder == WordOrder.HighWordFirst
                ? (words[0] << 16) | words[1]
                : (words[1] << 16) | words[0]),
            _ => throw new ArgumentOutOfRangeException(nameof(map), map.DataType, "Unknown data type."),
        };
        return (raw * map.Scale) + map.Offset;
    }
}
