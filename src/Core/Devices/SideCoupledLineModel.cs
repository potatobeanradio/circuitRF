using System.Numerics;
using CircuitRF.Core.Devices.Coupled;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;
using CircuitRF.Diagnostics;

namespace CircuitRF.Core.Devices;

/// <summary>
/// SCLIN, CPWGCLIN, CPWCLIN and GSCLIN — two like strips side by side, 4-port, ground-referenced, in CLIN's port order: 1 = line A near end,
/// 2 = line A far end, 3 = line B near end (beside 1), 4 = line B far end.
///
/// <para><b>SCLIN</b> is the pair between two planes in one dielectric, centred or not. <b>CPWGCLIN</b> is the pair on a
/// grounded substrate with ground copper on both sides. <b>CPWCLIN</b> is that pair with no plane under
/// its board. <b>GSCLIN</b> is SCLIN with that copper.</para>
///
/// <para>Physics in <see cref="SideCoupledPair"/>: circuitRF's 2D field solver on the cross-section, once per geometry, at
/// the first stamp. Each mode is a line of its own Z and εeff, static at every frequency. Conductor loss is integrated over
/// the solved charge, on the strips, the planes and the side grounds; dielectric loss is MLIN's filling-factor form, exact
/// for SCLIN and GSCLIN. Past a cross-section of a tenth of a wavelength the instance says so.</para>
///
/// <para>Parameters (SI): <c>W</c>, <c>S</c>, <c>L</c>, <c>T</c>, <c>Er</c>, <c>Sigma</c>, <c>TanD</c>, optional
/// <c>Roughness</c>; SCLIN's <c>H1</c> (the plane above) and <c>H2</c> (the plane below) as SLIN's; CPWGCLIN's and
/// CPWCLIN's <c>H</c> and <c>G</c> as CPWG's; GSCLIN's <c>H1</c>, <c>H2</c> and <c>G</c>.</para>
/// </summary>
public sealed class SideCoupledLineModel : ComponentModel, IReportsWarnings, IDcShortedTerminals, ICoupledPair
{
    public const string StriplineTypeName = "SCLIN", CoplanarTypeName = "CPWGCLIN", GroundedStriplineTypeName = "GSCLIN",
        OpenCoplanarTypeName = "CPWCLIN";

    public static bool IsType(string typeName) => typeName is StriplineTypeName or CoplanarTypeName or OpenCoplanarTypeName or GroundedStriplineTypeName;

    /// <summary>Lossless at DC: each strip a short end to end (1-2, 3-4).</summary>
    public IReadOnlyList<(int A, int B)> DcShortedTerminals { get; } = [(0, 1), (2, 3)];

    public override int PortCount => 4;
    public override ModelKind Kind => ModelKind.Linear;

    private readonly string _type;
    private readonly double _l, _sigma, _tanD, _rough;
    private readonly MicrostripValidityReporter _reporter;
    private readonly Lazy<BroadsideModes> _modes;

    /// <summary>The cross-section this instance stamps.</summary>
    public SideCoupledGeometry Geometry { get; }

    /// <summary>The solved modes (Ze, Zo, εeff, C matrices).</summary>
    public BroadsideModes Modes => _modes.Value;

    public IReadOnlyList<(string Key, string Message)> DrainWarnings() => _reporter.Drain();

    /// <param name="geometry">With a plane above it is an SCLIN; with a gap to side grounds, a CPWGCLIN, or without a lower plane a CPWCLIN; with both, a GSCLIN.</param>
    public SideCoupledLineModel(SideCoupledGeometry geometry, double l, double sigmaSPerM, double tanD, string instancePath,
        double roughnessMeters = 0.0)
    {
        _type = geometry.G is null ? StriplineTypeName : geometry.Above is not null ? GroundedStriplineTypeName : geometry.Plane ? CoplanarTypeName : OpenCoplanarTypeName;
        if (Refusal(_type, geometry, l) is { } why) throw new ArgumentException(why.Render());
        Geometry = geometry;
        _l = l; _sigma = sigmaSPerM; _tanD = tanD; _rough = roughnessMeters;
        _reporter = new MicrostripValidityReporter(instancePath);
        _modes = new Lazy<BroadsideModes>(() => SideCoupledPair.Solve(Geometry));
    }

    /// <summary>The coded refusal for a cross-section no such pair can have; null when it is valid.</summary>
    private static Diagnostic? Refusal(string part, SideCoupledGeometry g, double l)
    {
        (string Name, double Value)[] positive =
            [("W", g.W), ("S", g.S), (g.Above is null ? "H" : "H2", g.H), ("H1", g.Above ?? 1.0), ("G", g.G ?? 1.0)];
        foreach (var (name, value) in positive)
            if (!(value > 0.0))
                return Diagnostic.Create("side-coupled.not-positive", DiagnosticSeverity.Error,
                    "{part}: {name}={value} m must be positive.", ("part", part), ("name", name), ("value", value));
        if (!(l >= 0.0) || !(g.T >= 0.0))
            return Diagnostic.Create("side-coupled.negative", DiagnosticSeverity.Error,
                "{part}: L={l} m and T={t} m must not be negative.", ("part", part), ("l", l), ("t", g.T));
        if (!(g.EpsR >= 1.0))
            return Diagnostic.Create("side-coupled.er-below-one", DiagnosticSeverity.Error,
                "{part}: Er={er} is below 1; a dielectric's relative permittivity is at least that of vacuum.", ("part", part), ("er", g.EpsR));
        return null;
    }

    /// <summary>Per-mode propagation constants γ = α + jβ (1/m) at <paramref name="freqHz"/>.</summary>
    public (Complex Even, Complex Odd) Gamma(double freqHz)
    {
        // Between two planes in one dielectric the wave is TEM at any frequency; on an open board it is not
        if (Geometry.Above is null)
            BroadsideCoupledPair.ReportQuasiStatic(_type, Math.Max(Geometry.Span, Geometry.Height), Geometry.EpsR, freqHz, _reporter);
        return BroadsideCoupledPair.Gamma(Modes, freqHz, Geometry.EpsR, _sigma, _tanD, _rough);
    }

    public (double Ze, Complex GammaLengthEven, double Zo, Complex GammaLengthOdd) PairAt(double freqHz)
    {
        var (ge, go) = Gamma(freqHz);
        return (Modes.Ze, ge * _l, Modes.Zo, go * _l);
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        var (ze, ge, zo, go) = PairAt(omega / (2.0 * Math.PI));
        CLineModel.StampModalPair(mna, c.Nodes[0], c.Nodes[1], c.Nodes[2], c.Nodes[3], ze, ge, zo, go);
    }
}
