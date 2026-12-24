# ShopFloorQc.Spc

Statistical process control (SPC) calculations for .NET, from [ShopFloor QC](https://github.com/902amitay/shopfloor-qc).
The library targets .NET 10 and has no dependencies beyond the .NET runtime.

> Pre-release 0.x: the public API may still change between minor versions.

## Contents

- `IndividualsChart`: individuals / moving-range (I-MR) control limits from a baseline. Sigma is estimated from the average moving range (`MR-bar / d2`).
- `XbarRChart`: Shewhart X-bar / R limits from rational subgroups of size 2 to 10.
- `ControlChartConstants`: the Shewhart constants A2, D3, D4 and d2 for subgroup sizes 2 to 10.
- `WesternElectricRules`: Western Electric rules 1 to 4 evaluated against a center line and sigma.
- `Capability`: Cp and Cpk against two-sided specification limits.
- `Statistics`: mean and sample standard deviation.

Every public member has XML documentation, so editors show summaries and parameter descriptions.

## Example

```csharp
using ShopFloorQc.Spc;

// Phase I: readings from a stable period (bore diameter, mm) set the control limits.
double[] baseline =
[
    25.01, 24.99, 25.00, 25.02, 24.98, 25.00, 25.01, 24.99, 25.00, 25.01,
    24.99, 25.02, 25.00, 24.98, 25.01, 25.00, 24.99, 25.01, 25.00, 24.99,
];
var limits = IndividualsChart.Compute(baseline);   // I-MR: sigma = MR-bar / 1.128
Console.WriteLine($"CL={limits.Center:F3} UCL={limits.Ucl:F3} LCL={limits.Lcl:F3}");
// CL=25.000 UCL=25.048 LCL=24.952

// Phase II: test new readings against the frozen limits with Western Electric rules 1-4.
double[] readings = [25.00, 25.01, 24.99, 25.00, 25.09, 25.00];
foreach (var v in WesternElectricRules.Evaluate(readings, limits.Center, limits.Sigma))
{
    Console.WriteLine($"{v.Rule} at reading #{v.Index}");
}
// Rule1BeyondThreeSigma at reading #4

// Process capability against the specification limits 24.90 .. 25.10 mm.
var capability = Capability.Compute(limits.Center, limits.Sigma, lsl: 24.90, usl: 25.10);
Console.WriteLine($"Cp={capability.Cp:F2} Cpk={capability.Cpk:F2}");
// Cp=2.10 Cpk=2.10
```

## License

MIT. See the `LICENSE` file included in the package.
