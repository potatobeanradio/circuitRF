using System.Numerics;
using CircuitRF.Core.Devices.Coupled;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Core.Elaboration;
using NumFlat;
using RfCore;

namespace CircuitRF.Core.Devices;

/// <summary>
/// The cross-section of a line or a pair whose <c>FieldSolve</c> is on, base SI. What a part's formula leaves out is here
/// too: the coat over the metal and the metal's sloped sides. Two parts of one geometry share one solve.
/// </summary>
/// <param name="S">The gap in a pair; null for one strip.</param>
/// <param name="G">The gap to a coplanar ground on each side; null for none.</param>
/// <param name="H">The dielectric under the metal.</param>
/// <param name="Above">The dielectric up to a plane over the metal; null for an open board.</param>
/// <param name="Plane">A plane under the dielectric.</param>
/// <param name="MaskH">A coat that follows the metal (solder mask); 0 for none.</param>
/// <param name="CoverH">A flat dielectric over the metal; 0 for none. A mask is used before it.</param>
/// <param name="Etch">How much narrower the metal is at its top than at its foot, both sides together.</param>
/// <param name="Cutout">The width of an opening in the plane under the line, centred on it; 0 for none, and the next four are
/// then 0 too.</param>
/// <param name="CutoutH">The dielectric under that plane; 0 for air alone.</param>
/// <param name="CutoutPlane">A plane under that dielectric.</param>
/// <param name="Stack">A second strip over the first, on another layer; null for none. The metal of <paramref name="T"/> is then
/// the upper strip, <paramref name="H"/> is under the lower and <paramref name="Above"/> over the upper.</param>
public sealed record LineFieldGeometry(
    double W, double? S, double? G, double H, double? Above, bool Plane,
    double T, double EpsR, double TanD, double SigmaSPerM, double RoughnessMeters,
    double MaskH, double MaskEr, double MaskTanD, double CoverH, double CoverEr, double CoverTanD, double Etch,
    double Cutout = 0, double CutoutH = 0, double CutoutEr = 1, double CutoutTanD = 0, bool CutoutPlane = false,
    LineFieldStack? Stack = null);

/// <param name="Offset">From the lower strip's centre to the upper's.</param>
/// <param name="Hs">The lower strip's top to the upper's bottom; zero or less for strips beside each other (<see cref="Coupled.BroadsideGeometry"/>).</param>
/// <param name="LowerT">The lower strip's thickness.</param>
public sealed record LineFieldStack(double Offset, double Hs, double LowerT);

/// <summary>One mode of a solved line at one frequency.</summary>
/// <param name="Z0">√(L/C), Ω: real and nearly flat over frequency, where <paramref name="Zc"/> turns complex as R
/// overtakes ωL.</param>
/// <param name="Zc">The characteristic impedance with every loss, Ω. Equal to Z0 at 0 Hz.</param>
/// <param name="Gamma">The propagation constant, 1/m. Zero at 0 Hz.</param>
/// <param name="ConductorNpPerM">The part of the attenuation the metal causes.</param>
/// <param name="Eeff">The effective permittivity.</param>
public readonly record struct LineFieldMode(double Z0, Complex Zc, Complex Gamma, double ConductorNpPerM, double Eeff);

/// <summary>The modes of strips that differ: mode m is a line of <c>Zc[m]</c> and <c>Gamma[m]</c>, and carries the currents of
/// <see cref="Ti"/>'s column m (<see cref="MulticonductorLine.Block"/>). At 0 Hz lossless, with every gamma zero.</summary>
public sealed record LineFieldModes(Mat<double> Ti, IReadOnlyList<double> CurrentScale, Complex[] Zc, Complex[] Gamma);

/// <summary>A solved cross-section, asked for any frequency. One strip has the same mode twice.</summary>
public interface ILineFields
{
    (LineFieldMode Even, LineFieldMode Odd) At(double freqHz);

    /// <summary>A pair's own two modes, whose strips need not be alike: what an even and odd pair cannot say of one strip over
    /// another.</summary>
    LineFieldModes ModesAt(double freqHz);

    /// <summary>The heat a strip gives its grounds through the board, per metre and kelvin and per W/(m·K) of the board: a pair's
    /// with both strips as warm, and with one as cold as the other is warm. One strip has the same number twice.</summary>
    (double Even, double Odd) HeatShape { get; }
}

/// <summary>Where a <c>FieldSolve</c> line gets its fields. The solver is above this assembly, so <c>src/Design</c> supplies it.</summary>
public static class LineFields
{
    /// <summary>The instance parameter: <c>FieldSolve=yes</c>.</summary>
    public const string Parameter = "FieldSolve";

    /// <summary>The metal's narrowing from foot to top.</summary>
    public const string EtchParameter = "Etch";

    /// <summary>What lies over the metal, which a formula has no place for.</summary>
    public static readonly IReadOnlyList<string> CoatParameters = ["MaskH", "MaskEr", "MaskTanD", "CoverH", "CoverEr", "CoverTanD"];

    /// <summary>The width of an opening in the plane under a line.</summary>
    public const string CutoutParameter = "Cutout";

    /// <summary>What is under the plane that is cut, which a technology supplies: a dielectric, and whether a plane is under it.</summary>
    public static readonly IReadOnlyList<string> UnderCutoutParameters = ["CutoutH", "CutoutEr", "CutoutTanD", "CutoutPlane"];

    /// <summary>The parts over one plane, which can be cut.</summary>
    public static bool HasCutout(string componentType) =>
        componentType.ToUpperInvariant() is "MLIN" or "MCLIN" or "CPWG" or SideCoupledLineModel.CoplanarTypeName;

    private static readonly HashSet<string> Parts = new(StringComparer.OrdinalIgnoreCase)
        { "MLIN", "MCLIN", "CPWG", "SLIN", UngroundedCoplanarLineModel.TypeName, SideCoupledLineModel.StriplineTypeName, SideCoupledLineModel.CoplanarTypeName,
          GroundedStriplineModel.TypeName, SideCoupledLineModel.GroundedStriplineTypeName, SideCoupledLineModel.OpenCoplanarTypeName, "BCLIN", "MBCLIN" };

    /// <summary>The parts that can be solved: those with one cross-section of one strip or a pair.</summary>
    public static bool Applies(string componentType) => Parts.Contains(componentType);

    public static Func<LineFieldGeometry, ILineFields>? Source { get; set; }

    internal static ILineFields Solve(LineFieldGeometry g) =>
        (Source ?? throw new InvalidOperationException($"{Parameter}=yes needs circuitRF's field solver, which this program does not include."))(g);
}

/// <summary>
/// MLIN, CPWG, CPW, SLIN or GSLIN with <c>FieldSolve=yes</c>: the cross-section solved as a field once, then read at each frequency.
/// It stamps the line's complex impedance; <see cref="LineAt"/> gives the real √(L/C), which is what a run that steps the
/// line as a delay can use. Quasi-static, so a microstrip's dispersion is not in it.
/// </summary>
public sealed class FieldSolvedLineModel : ComponentModel, IPlanarLineModel, IDcShortedTerminals, IUniformLine, ITraceHeated
{
    /// <summary>Lossless at DC, as the part is by its formula.</summary>
    public IReadOnlyList<(int A, int B)> DcShortedTerminals { get; } = [(0, 1)];

    public override int PortCount => 2;
    public override ModelKind Kind => ModelKind.Linear;
    public string LineKind { get; }

    private readonly LineFieldGeometry _g;
    private readonly double _l;
    private readonly Lazy<ILineFields> _fields;
    private readonly MicrostripValidityReporter _reporter;

    public IReadOnlyList<(string Key, string Message)> DrainWarnings() => _reporter.Drain();

    /// <param name="trace">The trace a part with a board conductivity heats; null for none.</param>
    public FieldSolvedLineModel(string lineKind, LineFieldGeometry geometry, double lMeters, string instancePath, TraceLine? trace = null)
    {
        FieldSolvedLines.Check(lineKind, geometry);
        (LineKind, _g, _l) = (lineKind, geometry, lMeters);
        _reporter = new MicrostripValidityReporter(instancePath);
        _fields = new(() => LineFields.Solve(geometry));
        // The closed forms of a trace's heat are those of an unbroken plane
        Trace = geometry.Cutout > 0 && trace is not null ? trace with { Fields = _fields } : trace;
    }

    public TraceLine? Trace { get; }

    public Complex PinCurrent(double freqHz, Complex v1, Complex v2)
    {
        var m = Mode(freqHz);
        return TLineModel.UniformLinePinCurrent(m.Zc, m.Gamma * _l, v1, v2);
    }

    private LineFieldMode Mode(double freqHz)
    {
        if (freqHz > 0) FieldSolvedLines.ReportRange(LineKind, _g, freqHz, _reporter);
        return _fields.Value.At(Math.Max(freqHz, 0)).Odd;
    }

    public MicrostripLineParameters LineParameters(double freqHz)
    {
        var still = _fields.Value.At(0).Odd;
        var m = Mode(freqHz);
        return new MicrostripLineParameters(still.Z0, still.Eeff, m.Z0, m.Eeff, m.ConductorNpPerM,
            m.Gamma.Real - m.ConductorNpPerM, m.Gamma.Imaginary, 0);
    }

    public (double Z0, Complex GammaLength) LineAt(double freqHz)
    {
        var m = Mode(freqHz);
        return (m.Z0, m.Gamma * _l);
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        var m = Mode(omega / (2.0 * Math.PI));
        TLineModel.StampUniformLine(mna, c.Nodes[0], c.Nodes[1], m.Zc, m.Gamma * _l);
    }
}

/// <summary>MCLIN, SCLIN, CPWGCLIN, CPWCLIN or GSCLIN with <c>FieldSolve=yes</c>, on <see cref="FieldSolvedLineModel"/>'s terms: the pair's even and
/// odd modes, in CLIN's pin order.</summary>
public sealed class FieldSolvedPairModel : ComponentModel, IReportsWarnings, IDcShortedTerminals, ICoupledPair, ICoupledTraceHeated
{
    /// <summary>Lossless at DC: each strip a short end to end (1-2, 3-4).</summary>
    public IReadOnlyList<(int A, int B)> DcShortedTerminals { get; } = [(0, 1), (2, 3)];

    public override int PortCount => 4;
    public override ModelKind Kind => ModelKind.Linear;

    private readonly string _type;
    private readonly LineFieldGeometry _g;
    private readonly double _l;
    private readonly Lazy<ILineFields> _fields;
    private readonly MicrostripValidityReporter _reporter;

    public IReadOnlyList<(string Key, string Message)> DrainWarnings() => _reporter.Drain();

    public FieldSolvedPairModel(string type, LineFieldGeometry geometry, double lMeters, string instancePath, CoupledTrace? coupled = null)
    {
        FieldSolvedLines.Check(type, geometry);
        (_type, _g, _l) = (type, geometry, lMeters);
        _reporter = new MicrostripValidityReporter(instancePath);
        _fields = new(() => LineFields.Solve(geometry));
        Coupled = geometry.Cutout > 0 && coupled is not null ? coupled with { Strips = [.. coupled.Strips.Select(s => s with { Fields = _fields })] } : coupled;
    }

    public CoupledTrace? Coupled { get; }

    public IReadOnlyList<(int Near, int Far)> StripPins => DcShortedTerminals;

    /// <summary>The pair's modes at <paramref name="freqHz"/>, as stamped; 0 Hz is the static pair.</summary>
    public (LineFieldMode Even, LineFieldMode Odd) ModesAt(double freqHz)
    {
        if (freqHz > 0) FieldSolvedLines.ReportRange(_type, _g, freqHz, _reporter);
        return _fields.Value.At(Math.Max(freqHz, 0));
    }

    public (Complex[,] Self, Complex[,] Cross) Blocks(double freqHz, double lengthM)
    {
        var (e, o) = ModesAt(freqHz);
        return CLineModel.ModalBlocks(e.Zc, e.Gamma * lengthM, o.Zc, o.Gamma * lengthM);
    }

    public Complex[] PinCurrents(double freqHz, IReadOnlyList<Complex> near, IReadOnlyList<Complex> far)
    {
        var (s, c) = Blocks(Math.Max(0.0, freqHz), _l);
        return [s[0, 0] * near[0] + s[0, 1] * near[1] + c[0, 0] * far[0] + c[0, 1] * far[1],
                s[1, 0] * near[0] + s[1, 1] * near[1] + c[1, 0] * far[0] + c[1, 1] * far[1]];
    }

    public (double Ze, Complex GammaLengthEven, double Zo, Complex GammaLengthOdd) PairAt(double freqHz)
    {
        var (e, o) = ModesAt(freqHz);
        return (e.Z0, e.Gamma * _l, o.Z0, o.Gamma * _l);
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        var (e, o) = ModesAt(omega / (2.0 * Math.PI));
        CLineModel.StampModalPair(mna, c.Nodes[0], c.Nodes[1], c.Nodes[2], c.Nodes[3], e.Zc, e.Gamma * _l, o.Zc, o.Gamma * _l);
    }
}

/// <summary>BCLIN or MBCLIN with <c>FieldSolve=yes</c>: one strip over the other, stamped by the modes the two have together. Their
/// strips differ, so this is not <see cref="FieldSolvedPairModel"/>'s even and odd pair. Pins as CLIN's, the upper strip first.</summary>
public sealed class FieldSolvedStackedPairModel : ComponentModel, IReportsWarnings, IDcShortedTerminals
{
    /// <summary>Lossless at DC: each strip a short end to end (1-2, 3-4).</summary>
    public IReadOnlyList<(int A, int B)> DcShortedTerminals { get; } = [(0, 1), (2, 3)];

    public override int PortCount => 4;
    public override ModelKind Kind => ModelKind.Linear;

    private readonly string _type;
    private readonly LineFieldGeometry _g;
    private readonly double _l;
    private readonly Lazy<ILineFields> _fields;
    private readonly MicrostripValidityReporter _reporter;

    public IReadOnlyList<(string Key, string Message)> DrainWarnings() => _reporter.Drain();

    public FieldSolvedStackedPairModel(string type, LineFieldGeometry geometry, double lMeters, string instancePath)
    {
        ArgumentNullException.ThrowIfNull(geometry.Stack);
        FieldSolvedLines.Check(type, geometry);
        (_type, _g, _l) = (type, geometry, lMeters);
        _reporter = new MicrostripValidityReporter(instancePath);
        _fields = new(() => LineFields.Solve(geometry));
    }

    public override void Stamp(IMnaContext mna, ElaboratedComponent c, double omega)
    {
        double f = Math.Max(omega / (2.0 * Math.PI), 0);
        if (f > 0) FieldSolvedLines.ReportRange(_type, _g, f, _reporter);
        var m = _fields.Value.ModesAt(f);
        var (self, cross) = CLineModel.GeneralBlocks(m.Ti, m.CurrentScale, m.Zc, [.. m.Gamma.Select(g => g * _l)]);
        int[] near = [c.Nodes[0], c.Nodes[2]], far = [c.Nodes[1], c.Nodes[3]];
        for (int a = 0; a < 2; a++)
            for (int b = 0; b < 2; b++)
            {
                mna.AddBlockAdmittance(near[a], near[b], self[a, b]);
                mna.AddBlockAdmittance(far[a], far[b], self[a, b]);
                mna.AddBlockAdmittance(near[a], far[b], cross[a, b]);
                mna.AddBlockAdmittance(far[a], near[b], cross[a, b]);
            }
    }
}

internal static class FieldSolvedLines
{
    /// <summary>Refuses a cross-section no line can have, naming the dimension.</summary>
    public static void Check(string part, LineFieldGeometry g)
    {
        foreach (var (name, value) in new[] { ("W", g.W), ("S", g.S ?? 1), ("G", g.G ?? 1), (g.Above is null ? "H" : "H2", g.H), ("H1", g.Above ?? 1), ("Sigma", g.SigmaSPerM) })
            if (!(value > 0)) throw new ArgumentException(FormattableString.Invariant($"{part}: {name}={value} must be positive."));
        foreach (var (name, value) in new[] { ("T", g.T), ("TanD", g.TanD), ("Roughness", g.RoughnessMeters), ("MaskH", g.MaskH), ("CoverH", g.CoverH),
                     ("Cutout", g.Cutout), ("CutoutH", g.CutoutH), ("CutoutTanD", g.CutoutTanD) })
            if (!(value >= 0)) throw new ArgumentException(FormattableString.Invariant($"{part}: {name}={value} must not be negative."));
        foreach (var (name, value) in new[] { ("Er", g.EpsR), ("MaskEr", g.MaskEr), ("CoverEr", g.CoverEr), ("CutoutEr", g.CutoutEr) })
            if (!(value >= 1)) throw new ArgumentException(FormattableString.Invariant($"{part}: {name}={value} is below 1."));
        if (!(g.Etch >= 0) || g.Etch > 0.9 * g.W)
            throw new ArgumentException(FormattableString.Invariant($"{part}: Etch={g.Etch} m must be from 0 to 0.9 of W ({g.W} m)."));
    }

    /// <summary>Between two planes in one dielectric the wave is TEM at any frequency; on an open board it is not.</summary>
    public static void ReportRange(string part, LineFieldGeometry g, double freqHz, MicrostripValidityReporter reporter)
    {
        if (g.Above is null) BroadsideCoupledPair.ReportQuasiStatic(part, g.H + g.CutoutH + (g.Stack is { } s ? s.LowerT + s.Hs : 0), g.EpsR, freqHz, reporter);
    }
}
