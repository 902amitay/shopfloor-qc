using System.Globalization;

namespace ShopFloorQc.ModbusSimulator;

/// <summary>Process behaviour the simulator reproduces.</summary>
public enum ScenarioKind
{
    /// <summary>In-control process: normal noise around nominal.</summary>
    Steady,

    /// <summary>Linear mean drift (tool wear): + Magnitude sigma per sample from StartAfter on.</summary>
    Drift,

    /// <summary>Step change of the mean by Magnitude sigma from StartAfter on (new batch, wrong offset).</summary>
    Shift,

    /// <summary>Noise bursts: sigma x Magnitude for Duration samples, repeating every Period samples, from StartAfter on.</summary>
    NoiseBurst,

    /// <summary>Values stay in control, but the device goes offline for DisconnectMs every Period samples, from StartAfter on.</summary>
    Disconnect,
}

/// <summary>Scenario parameters. Units: samples (device updates) and process sigmas.</summary>
public sealed record ScenarioOptions
{
    /// <summary>Scenario kind.</summary>
    public ScenarioKind Kind { get; init; } = ScenarioKind.Steady;

    /// <summary>In-control samples before the scenario starts (gives SPC a clean baseline).</summary>
    public int StartAfter { get; init; } = 50;

    /// <summary>Drift: sigmas per sample. Shift: sigmas. NoiseBurst: sigma multiplier.</summary>
    public double Magnitude { get; init; } = double.NaN;

    /// <summary>NoiseBurst: burst length in samples.</summary>
    public int Duration { get; init; } = 10;

    /// <summary>NoiseBurst / Disconnect: repeat period in samples.</summary>
    public int Period { get; init; } = 50;

    /// <summary>Disconnect: how long the device stays offline.</summary>
    public int DisconnectMs { get; init; } = 3000;

    /// <summary>Magnitude with the per-kind default applied.</summary>
    public double EffectiveMagnitude => double.IsNaN(Magnitude)
        ? Kind switch { ScenarioKind.Drift => 0.05, ScenarioKind.Shift => 2.0, ScenarioKind.NoiseBurst => 4.0, _ => 0.0 }
        : Magnitude;

    /// <summary>Validate the parameters.</summary>
    public void Validate()
    {
        if (!Enum.IsDefined(Kind))
        {
            throw new ArgumentException($"Unknown scenario {Kind}.");
        }

        if (StartAfter < 0 || Duration < 1 || Period < 1 || DisconnectMs < 1 || !double.IsFinite(EffectiveMagnitude))
        {
            throw new ArgumentException("Scenario parameters must be positive (start-after >= 0) and magnitude finite.");
        }

        if (Kind == ScenarioKind.NoiseBurst && (EffectiveMagnitude <= 0 || Duration > Period))
        {
            throw new ArgumentException("noise-burst needs magnitude > 0 and duration <= period.");
        }
    }

    /// <summary>Parse a kebab-case scenario name (steady, drift, shift, noise-burst, disconnect).</summary>
    public static ScenarioKind ParseKind(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        return Enum.TryParse<ScenarioKind>(name.Replace("-", string.Empty, StringComparison.Ordinal), ignoreCase: true, out var kind) && Enum.IsDefined(kind)
            ? kind
            : throw new ArgumentException(string.Create(CultureInfo.InvariantCulture, $"Unknown scenario '{name}'. Use steady, drift, shift, noise-burst or disconnect."));
    }
}

/// <summary>
/// Applies a <see cref="ScenarioOptions"/> to the samples of a <see cref="MeasurementGenerator"/>. Deterministic for a
/// given generator seed: sample <c>i</c> (0-based) always has the same mean offset and sigma factor.
/// </summary>
public sealed class ScenarioGenerator
{
    private readonly MeasurementGenerator _generator;
    private readonly ScenarioOptions _scenario;

    /// <summary>Create a scenario generator.</summary>
    public ScenarioGenerator(MeasurementGenerator generator, ScenarioOptions scenario)
    {
        _generator = generator ?? throw new ArgumentNullException(nameof(generator));
        _scenario = scenario ?? throw new ArgumentNullException(nameof(scenario));
        scenario.Validate();
    }

    /// <summary>Index of the next sample.</summary>
    public int SampleIndex { get; private set; }

    /// <summary>Mean offset (engineering units) of sample <paramref name="i"/>.</summary>
    public double MeanOffset(int i)
    {
        var k = i - _scenario.StartAfter;
        return _scenario.Kind switch
        {
            ScenarioKind.Drift when k >= 0 => (k + 1) * _scenario.EffectiveMagnitude * _generator.Sigma,
            ScenarioKind.Shift when k >= 0 => _scenario.EffectiveMagnitude * _generator.Sigma,
            _ => 0.0,
        };
    }

    /// <summary>Sigma multiplier of sample <paramref name="i"/>.</summary>
    public double SigmaFactor(int i)
    {
        var k = i - _scenario.StartAfter;
        return _scenario.Kind == ScenarioKind.NoiseBurst && k >= 0 && k % _scenario.Period < _scenario.Duration ? _scenario.EffectiveMagnitude : 1.0;
    }

    /// <summary>True when the device should go offline before publishing sample <paramref name="i"/>.</summary>
    public bool DisconnectBefore(int i)
    {
        var k = i - _scenario.StartAfter;
        return _scenario.Kind == ScenarioKind.Disconnect && k >= 0 && k % _scenario.Period == 0;
    }

    /// <summary>Next sample with the scenario applied.</summary>
    public double Next()
    {
        var i = SampleIndex++;
        var noise = _generator.Next() - _generator.Nominal; // generator's own Shift is kept for compatibility
        return _generator.Nominal + MeanOffset(i) + (noise * SigmaFactor(i));
    }
}
