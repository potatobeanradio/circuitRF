using CircuitRF.Engine.Mom;
using CircuitRF.Engine.Mom.LineSolver;

namespace CircuitRF.Design.Layout.Em.LineSolver;

/// <summary>
/// Complete physical parameter set for a PCB transmission-line cross section. All lengths are in
/// metres, frequencies in Hz, and conductivities in S/m.
/// </summary>
public sealed record LineStructureParameters
{
    public double H1 { get; init; } = 127e-6;
    public double H2 { get; init; } = 200e-6;
    public double H3 { get; init; } = 150e-6;

    public double Er1   { get; init; } = 3.66;
    public double TanD1 { get; init; } = 0.004;
    public double Er2   { get; init; } = 3.66;
    public double TanD2 { get; init; } = 0.004;
    public double Er3   { get; init; } = 3.66;
    public double TanD3 { get; init; } = 0.004;

    /// <summary>Lower (core-facing) trace width W1 (m).</summary>
    public double W1 { get; init; } = 250e-6;

    /// <summary>Upper (top) trace width W2 (m). W2 &lt; W1 models chemical trapezoidal etchback.</summary>
    public double W2 { get; init; } = 225e-6;

    /// <summary>Edge-to-edge separation S between coupled traces at their lower width W1 (m).</summary>
    public double S { get; init; } = 150e-6;

    /// <summary>Copper trace thickness T (m).</summary>
    public double T { get; init; } = 35e-6;

    /// <summary>Gap D1 from signal trace lower edge to coplanar ground pour (m).</summary>
    public double D1 { get; init; } = 150e-6;

    /// <summary>Conformal solder-mask thickness over bare substrate C1 (m).</summary>
    public double C1 { get; init; } = 25e-6;

    /// <summary>Conformal solder-mask thickness over trace top C2 (m).</summary>
    public double C2 { get; init; } = 18e-6;

    /// <summary>Conformal solder-mask thickness between/adjacent to trace sidewalls C3 (m).</summary>
    public double C3 { get; init; } = 20e-6;

    public double CEr   { get; init; } = 3.40;
    public double CTanD { get; init; } = 0.022;

    public double ConductivitySm { get; init; } = 5.8e7;

    public DielectricDispersionKind Dispersion { get; init; } = DielectricDispersionKind.WidebandDebye;
    public double RefFreqHz { get; init; } = 1.0e9;

    public RoughnessSpec BottomRoughness   { get; init; } = new(RoughnessModelKind.CannonballHuray, 2.5e-6);
    public RoughnessSpec TopRoughness      { get; init; } = new(RoughnessModelKind.CannonballHuray, 1.0e-6);
    public RoughnessSpec SidewallRoughness { get; init; } = new(RoughnessModelKind.HammerstadBekkadal, 0.5e-6);
    public RoughnessSpec PlaneRoughness    { get; init; } = new(RoughnessModelKind.CannonballHuray, 1.5e-6);

    public double LineLengthM { get; init; } = 0.05;
    public double Z0RefOhms   { get; init; } = 50.0;

    public bool EnableInternalImpedance { get; init; } = true;
    public EmMeshSettings? Mesh { get; init; }
}

public sealed record LineSolverRequest(
    LineStructureKind        Kind,
    LineStructureParameters  Parameters,
    double                   FreqMinHz = 1.0e3,
    double                   FreqMaxHz = 40.0e9,
    int                      PointCount = 121,
    bool                     LogSpacing = true,
    IReadOnlyList<double>?   ExplicitFrequenciesHz = null);

public sealed record LineSolverResult(
    LineStructureKind        Kind,
    LineStructureParameters  Parameters,
    CrossSectionProblem      Problem,
    LineFieldSweepResult  Solve,
    double?                  ClosedFormZ0Ohms,
    string?                  ClosedFormName,
    IReadOnlyList<string>    Warnings);

public enum GoalSeekParameter
{
    TraceWidth,
    TraceSpacing,
    SubstrateHeight1,
    CoplanarGap,
}

public sealed record GoalSeekResult(
    bool                     Converged,
    double                   TargetOhms,
    double                   AchievedOhms,
    double                   ParameterValueM,
    int                      Iterations,
    LineStructureParameters  UpdatedParameters,
    LineFieldSweepResult? Solve,
    string?                  RefusalReason);

public sealed record SensitivityItem(
    string Name,
    string NominalLabel,
    string ToleranceLabel,
    double LowZOhms,
    double HighZOhms,
    double HalfSpreadOhms);

public sealed record SensitivityReport(
    double                        NominalZOhms,
    double                        FreqHz,
    double                        RssMinusOhms,
    double                        RssPlusOhms,
    double                        WorstMinOhms,
    double                        WorstMaxOhms,
    IReadOnlyList<SensitivityItem> Items);

public enum ViaStubStatus
{
    Go,
    Marginal,
    BackdrillRequired,
}

public sealed record ViaStubResult(
    double        StubLengthM,
    double        Er,
    double        BitRateGbps,
    double        ResonantFreqHz,
    double        NyquistFreqHz,
    double        RatioToNyquist,
    ViaStubStatus Status,
    string        Summary);

public sealed record TechnologyStackupPreset(
    string                  LayerName,
    LineStructureKind       Kind,
    LineStructureParameters Parameters,
    string                  Summary);
