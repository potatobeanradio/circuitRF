// The Line Calculator's coupled parts: MCLIN, SCLIN, CPWGCLIN, MBCLIN and BCLIN by their even and odd modes, MCLINN and MCLA by
// the modes of the strip in the middle.

using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Coupled;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Engine.Mom.LineSolver;
using static CircuitRF.Design.Layout.Em.TransmissionLineException;

namespace CircuitRF.Design.Layout.Em;

/// <summary>A pair by its two modes. Ze and Zo, or Z0 and the coupling in dB, are one statement written two ways:
/// editing either restates the other.</summary>
internal abstract class CoupledPairElement(LineCalcPart part, string label) : LineCalcElement(part, label)
{
    /// <summary>10 dB in 50 Ω.</summary>
    public override IReadOnlyList<LineCalcBox> Electrical { get; } =
    [
        new("Ze", "Ze, even mode", LineCalcQuantity.Impedance, 69.3713), new("Zo", "Zo, odd mode", LineCalcQuantity.Impedance, 36.0380),
        new("Z0", "Z0 = √(Ze·Zo)", LineCalcQuantity.Impedance, 50), new("C", "Coupling", LineCalcQuantity.Decibel, 10),
        new("Zd", "Differential = 2·Zo", LineCalcQuantity.Impedance, 72.0760), Phase,
    ];

    /// <summary>Two dimensions meet both modes. One dimension meets the odd mode, which is the differential impedance.</summary>
    public override IReadOnlyList<string> Targets(string? adjust) => adjust?.Contains(',') == false ? ["Zd", "Phase"] : base.Targets(adjust);
    public override IReadOnlyList<string> Solved(string? adjust) => [.. (adjust ?? Adjustable[0]).Split(','), "L"];

    protected override IReadOnlyDictionary<string, double> SynthesizeCore(LineCalcValues v, string? adjust) =>
        adjust?.Contains(',') == false ? OneDimension(v, adjust, "Zd", AnalyzeCore, null) : SynthesizePair(v);

    protected abstract IReadOnlyDictionary<string, double> SynthesizePair(LineCalcValues v);

    public override bool HasField => true;

    protected override LineCalcAnswer FieldAnswer(LineFieldPoint p, LineCalcValues v, IReadOnlyList<string> warnings) =>
        Answer(p.ZEven, p.ZOdd, p.EeffEven, p.EeffOdd, p.AlphaEvenDbPerM / DbPerNeper, p.AlphaTotalDbPerM / DbPerNeper,
            v.NotNegative("L"), p.FreqHz, warnings);

    protected override IReadOnlyDictionary<string, double> SynthesizeFieldCore(LineCalcValues v, string? adjust,
        Func<LineCalcValues, LineCalcAnswer> analyze, IReadOnlyDictionary<string, double>? start)
    {
        if (adjust?.Contains(',') == false) return OneDimension(v, adjust, "Zd", analyze, start);
        var (ze, zo) = Asked(v);
        return TwoDimensions(v, Adjustable[0].Split(','), (ze, zo), analyze, start);
    }

    public override IReadOnlyDictionary<string, double?> Restate(LineCalcValues v, string edited)
    {
        double a, b;
        switch (edited)
        {
            case "Ze" or "Zo" or "Zd":
                (a, b) = (v.Or("Ze", 0), edited == "Zd" ? v.Or("Zd", 0) / 2 : v.Or("Zo", 0));
                bool pair = b > 0 && a > b;
                return new Dictionary<string, double?>
                {
                    [edited == "Zd" ? "Zo" : "Zd"] = b > 0 ? edited == "Zd" ? b : 2 * b : null,
                    ["Z0"] = pair ? Math.Sqrt(a * b) : null, ["C"] = pair ? CouplingDb(a, b) : null,
                };
            case "Z0" or "C":
                (a, b) = (v.Or("Z0", 0), v.Or("C", 0));
                if (!(a > 0 && b > 0)) return new Dictionary<string, double?> { ["Ze"] = null, ["Zo"] = null, ["Zd"] = null };
                var (ze, zo) = CoupledLineSynthesis.ModeImpedances(b, a);
                return new Dictionary<string, double?> { ["Ze"] = ze, ["Zo"] = zo, ["Zd"] = 2 * zo };
            default:
                return base.Restate(v, edited);
        }
    }

    protected static double CouplingDb(double ze, double zo) => -20 * Math.Log10(CoupledLineSynthesis.Coupling(ze, zo));

    protected static (double Ze, double Zo) Asked(LineCalcValues v)
    {
        double ze = v.Positive("Ze"), zo = v.Positive("Zo");
        return ze > zo ? (ze, zo) : throw Refuse("modes-reversed", "Ze must be greater than Zo.");
    }

    /// <summary>The answer for solved modes; losses in Np/m.</summary>
    protected static LineCalcAnswer Answer(double ze, double zo, double eeffE, double eeffO, double lossE, double lossO,
        double l, double f, IReadOnlyList<string> warnings)
    {
        // One length has two phases; the parts take the mean εeff for theirs (CoupledLineSynthesis)
        double phase = PhaseDeg((eeffE + eeffO) / 2, l, f);
        return new(new Dictionary<string, double>
            { ["Ze"] = ze, ["Zo"] = zo, ["Z0"] = Math.Sqrt(ze * zo), ["C"] = CouplingDb(ze, zo), ["Zd"] = 2 * zo, ["Phase"] = phase },
        [
            new("Ze", ze, LineCalcQuantity.Impedance), new("Zo", zo, LineCalcQuantity.Impedance),
            new("Differential, 2·Zo", 2 * zo, LineCalcQuantity.Impedance), new("Common, Ze/2", ze / 2, LineCalcQuantity.Impedance),
            new("Coupling at a quarter wave", CouplingDb(ze, zo), LineCalcQuantity.Decibel),
            .. ModeRows(eeffE, eeffO, lossE, lossO, l, f),
        ], warnings);
    }

    internal static IReadOnlyList<LineCalcReading> ModeRows(double eeffE, double eeffO, double lossE, double lossO, double l, double f) =>
    [
        new("Phase, even mode", PhaseDeg(eeffE, l, f), LineCalcQuantity.Angle), new("Phase, odd mode", PhaseDeg(eeffO, l, f), LineCalcQuantity.Angle),
        new("Effective εr, even mode", eeffE, LineCalcQuantity.Number), new("Effective εr, odd mode", eeffO, LineCalcQuantity.Number),
        new("Loss, even mode", DbPerNeper * lossE * l, LineCalcQuantity.Decibel), new("Loss, odd mode", DbPerNeper * lossO * l, LineCalcQuantity.Decibel),
    ];
}

/// <summary>MCLIN: strips side by side.</summary>
internal sealed class CoupledMicrostripElement() : CoupledPairElement(LineCalcPart.CoupledMicrostrip, "Coupled lines, side by side (MCLIN)")
{
    public override IReadOnlyList<LineCalcBox> Physical { get; } =
        [Length("W", "W, width", 2.6e-3), Length("S", "S, gap", 0.4e-3), Length("L", "L, length", 17.5e-3)];
    public override IReadOnlyList<string> Adjustable => ["W,S", "W", "S"];
    public override LineDetailUse Details => LineDetailUse.Cover | LineDetailUse.LowerLayer | LineDetailUse.Cutout;

    protected override LineCrossSection SectionCore(LineCalcValues v, LineBoardDetails d) =>
        LineCrossSection.Planar(Board(v, v.Positive("H")), d, v.Positive("W"), v.Positive("S"), null, true, null, ("H", ""));

    protected override LineCalcAnswer AnalyzeCore(LineCalcValues v)
    {
        double l = v.NotNegative("L"), f = v.Positive("F");
        var s = v.Substrate();
        var model = new MicrostripCoupledLineModel(v["W"], v["S"], l, s.HMeters, s.TMeters, s.EpsR, s.SigmaSPerM, s.TanD, ToolName);
        var m = model.ModesAt(f);
        var (even, odd) = model.Gamma(f, m);
        return Answer(m.Ze, m.Zo, m.EeffE, m.EeffO, even.Real, odd.Real, l, f, Messages(model));
    }

    protected override IReadOnlyDictionary<string, double> SynthesizePair(LineCalcValues v)
    {
        double f = v.Positive("F"), phase = v.NotNegative("Phase");
        var (ze, zo) = Asked(v);
        var g = CoupledLineSynthesis.Synthesize(ze, zo, f, v.Substrate(), "MCLIN");
        return new Dictionary<string, double>
            { ["W"] = g.WMeters, ["S"] = g.SMeters, ["L"] = LengthM((g.Modes.EeffE + g.Modes.EeffO) / 2, phase, f) };
    }
}

/// <summary>MBCLIN and BCLIN: one strip over the other, on two metal layers.</summary>
internal sealed class BroadsideElement(bool stripline) : CoupledPairElement(
    stripline ? LineCalcPart.BroadsideStripline : LineCalcPart.BroadsideMicrostrip,
    stripline ? "Coupled stripline, stacked (BCLIN)" : "Coupled lines, stacked (MBCLIN)")
{
    public override IReadOnlyList<LineCalcBox> Physical { get; } =
        [Length("W", "W, width", 0.4e-3), Length("O", "O, centre offset", 0.4e-3), Length("L", "L, length", 17e-3)];
    public override IReadOnlyList<string> Adjustable => ["W,O", "W"];
    public override LineDetailUse Details => stripline ? LineDetailUse.None : LineDetailUse.Cover;
    public override bool FieldSolved => true;

    public override IReadOnlyList<LineCalcBox> Substrate { get; } =
    [
        Frequency, Er, TanD,
        .. stripline ? [Length("Ha", "Ha, to top plane", 0.2e-3)] : Array.Empty<LineCalcBox>(),
        Length("Hs", "Hs, between strips", 0.1e-3),
        Length("Hb", stripline ? "Hb, to bottom plane" : "Hb, to ground", 0.2e-3), Thickness, Sigma,
    ];

    protected override LineCalcAnswer AnalyzeCore(LineCalcValues v)
    {
        double l = v.NotNegative("L"), f = v.Positive("F"), w = v["W"], o = v["O"];
        SectionCore(v, LineBoardDetails.Bare);   // refuses strips in each other or in a plane, by the names of the boxes
        var stack = Stack(v);
        var m = BroadsideSynthesis.ModesOf(w, o, stack);
        var reporter = new MicrostripValidityReporter(ToolName);
        BroadsideCoupledPair.ReportLimits(stripline ? "BCLIN" : "MBCLIN", m,
            new BroadsideGeometry(w, o, stack.Hs, stack.Hb, stack.Ta, stack.Tb, stack.EpsR, stripline ? stack.Ha : null, stack.Hd), f, reporter);
        var (even, odd) = BroadsideCoupledPair.Gamma(m, f, stack.EpsR, stack.SigmaSPerM, stack.TanD, 0);
        return Answer(m.Ze, m.Zo, m.EeffE, m.EeffO, even.Real, odd.Real, l, f, [.. reporter.Drain().Select(x => x.Message)]);
    }

    protected override IReadOnlyDictionary<string, double> SynthesizePair(LineCalcValues v)
    {
        double f = v.Positive("F"), phase = v.NotNegative("Phase");
        var (ze, zo) = Asked(v);
        var (w, o, _, m) = BroadsideSynthesis.Synthesize(ze, zo, f, Stack(v), stripline ? "BCLIN" : "MBCLIN");
        return new Dictionary<string, double> { ["W"] = w, ["O"] = o, ["L"] = LengthM((m.EeffE + m.EeffO) / 2, phase, f) };
    }

    protected override LineCrossSection SectionCore(LineCalcValues v, LineBoardDetails d) =>
        LineCrossSection.Stacked(Board(v, v.Positive("Hb")), d, v.Positive("W"), v.NotNegative("O"), v.Positive("Hb"), v.Finite("Hs"),
            stripline ? v.Positive("Ha") : null);

    /// <summary>Strips at heights that meet are side by side, which O must keep them.</summary>
    private static bool Beside(LineCalcValues v) => BroadsideGeometry.Overlap(1, 0, v.Finite("Hs"), v.NotNegative("T"), v.NotNegative("T"));

    protected override double Clearance(LineCalcValues v) => Beside(v) ? 1 : 0;
    protected override double Most(LineCalcValues v, string key) => key == "W" && Beside(v) ? v.Positive("O") : double.PositiveInfinity;

    /// <summary>MBCLIN as placed by default: the upper strip on the dielectric's surface, open above.</summary>
    private BroadsideStack Stack(LineCalcValues v)
    {
        double hs = v.Finite("Hs"), hb = v.Positive("Hb"), t = v.NotNegative("T");
        double ha = stripline ? v.Positive("Ha") : double.NaN;
        return new BroadsideStack(hs, hb, ha, stripline ? hb + t + hs + t + ha : double.NaN, t, t, v.Er(), v.Positive("Sigma"), v.NotNegative("TanD"), stripline);
    }
}

/// <summary>SCLIN, CPWGCLIN, CPWCLIN and GSCLIN: strips side by side between two planes, between coplanar grounds, or both.</summary>
internal sealed class CoupledPlanarElement(LineCalcPart part, string label) : CoupledPairElement(part, label)
{
    private readonly bool _planes = part is LineCalcPart.CoupledStripline or LineCalcPart.CoupledGroundedStripline, _under = part != LineCalcPart.CoupledCoplanar, _coplanar = part != LineCalcPart.CoupledStripline;

    public override LineDetailUse Details => _planes ? LineDetailUse.OtherAbove : _under ? LineDetailUse.Cover | LineDetailUse.LowerLayer | LineDetailUse.Cutout : LineDetailUse.Cover | LineDetailUse.LowerLayer;
    public override bool FieldSolved => true;
    public override IReadOnlyList<string> Adjustable => ["W,S", "W", "S"];
    public override IReadOnlyList<LineCalcBox> Physical { get; } = part switch
    {
        LineCalcPart.CoupledGroundedCoplanar or LineCalcPart.CoupledCoplanar =>
            [Length("W", "W, width", 1.5e-3), Length("S", "S, gap", 0.4e-3), Length("G", "G, gap to ground", 0.4e-3), Length("L", "L, length", 17e-3)],
        LineCalcPart.CoupledGroundedStripline =>
            [Length("W", "W, width", 0.14e-3), Length("S", "S, gap", 0.1e-3), Length("G", "G, gap to ground", 0.15e-3), Length("L", "L, length", 15e-3)],
        _ => [Length("W", "W, width", 0.17e-3), Length("S", "S, gap", 0.1e-3), Length("L", "L, length", 15e-3)],
    };
    public override IReadOnlyList<LineCalcBox> Substrate => _planes ? StriplineBoxes : MicrostripBoxes;

    protected override LineCrossSection SectionCore(LineCalcValues v, LineBoardDetails d)
    {
        double? g = _coplanar ? v.Positive("G") : null;
        return _planes
            ? LineCrossSection.Planar(Board(v, v.Positive("Hb")), d, v.Positive("W"), v.Positive("S"), g, true, v.Positive("Ha"), ("Hb", "Ha"))
            : LineCrossSection.Planar(Board(v, v.Positive("H")), d, v.Positive("W"), v.Positive("S"), g, _under, null, ("H", ""));
    }

    protected override LineCalcAnswer AnalyzeCore(LineCalcValues v)
    {
        double l = v.NotNegative("L"), f = v.Positive("F");
        var geometry = new SideCoupledGeometry(v["W"], v["S"], v.NotNegative("T"), v[_planes ? "Hb" : "H"], v.Er(),
            _planes ? v["Ha"] : null, _coplanar ? v["G"] : null, _under);
        var model = new SideCoupledLineModel(geometry, l, v.Positive("Sigma"), v.NotNegative("TanD"), ToolName);
        var (even, odd) = model.Gamma(f);
        var m = model.Modes;
        return Answer(m.Ze, m.Zo, m.EeffE, m.EeffO, even.Real, odd.Real, l, f, Messages(model));
    }

    protected override IReadOnlyDictionary<string, double> SynthesizePair(LineCalcValues v) =>
        TwoDimensions(v, ["W", "S"], Asked(v), AnalyzeCore, null);
}

/// <summary>
/// MCLINN and MCLA with strips and gaps all alike, seen from the strip in the middle: Ze with every strip driven alike, Zo
/// with neighbours driven opposite. With two strips these are MCLIN's modes. The outer strips, with a neighbour on one side
/// only, differ; a filter's own widths and gaps are the filter designer's.
/// </summary>
internal sealed class CoupledArrayElement() : LineCalcElement(LineCalcPart.CoupledArray, "Coupled array, N strips (MCLA, MCLINN)")
{
    private const int MaxStrips = 16;
    private const double MinOverH = 0.05, MaxOverH = 20;

    public override IReadOnlyList<LineCalcBox> Physical { get; } =
    [
        new("N", "N, strips", LineCalcQuantity.Count, 3), Length("W", "W, width", 2.3e-3), Length("S", "S, gap", 1e-3),
        Length("L", "L, length", 17.5e-3),
    ];
    public override IReadOnlyList<LineCalcBox> Electrical { get; } =
    [
        new("Ze", "Ze, strips driven alike", LineCalcQuantity.Impedance, 75), new("Zo", "Zo, neighbours opposite", LineCalcQuantity.Impedance, 42), Phase,
    ];
    public override IReadOnlyList<string> Solved(string? adjust) => ["W", "S", "L"];
    public override bool FieldSolved => true;

    private sealed record Modes(double Ze, double Zo, double EeffE, double EeffO, MultiLineSection Section);

    protected override LineCalcAnswer AnalyzeCore(LineCalcValues v)
    {
        double w = v["W"], gap = v["S"], l = v.NotNegative("L"), f = v.Positive("F");
        int n = Strips(v);
        var s = v.Substrate();
        // Constructed for the part's own refusals and what it reports; solving goes through its cache
        var model = new MicrostripMultiLineModel(Alike(n, w), Alike(n - 1, gap), l, s, ToolName);
        var m = ModesOf(n, w, gap, s);
        var reporter = new MicrostripValidityReporter(ToolName);
        BroadsideCoupledPair.ReportQuasiStatic(MicrostripMultiLineModel.TypeName, m.Section.Span, s.EpsR, f, reporter);
        double Loss(double z, double eeff) => MicrostripLoss.ConductorLossNpPerM(f, s.SigmaSPerM, w, s.HMeters, s.TMeters, z)
                                            + BroadsideCoupledPair.DielectricLoss(f, s.EpsR, eeff, s.TanD);
        int mid = (n - 1) / 2, next = mid + 1;
        double phase = PhaseDeg((m.EeffE + m.EeffO) / 2, l, f);
        return new(new Dictionary<string, double> { ["Ze"] = m.Ze, ["Zo"] = m.Zo, ["Phase"] = phase },
        [
            new("Ze", m.Ze, LineCalcQuantity.Impedance), new("Zo", m.Zo, LineCalcQuantity.Impedance),
            new("Neighbours, inductive L12/L11", m.Section.L[mid, next] / m.Section.L[mid, mid], LineCalcQuantity.Number),
            new("Neighbours, capacitive C12/C11", -m.Section.C[mid, next] / m.Section.C[mid, mid], LineCalcQuantity.Number),
            .. CoupledPairElement.ModeRows(m.EeffE, m.EeffO, Loss(m.Ze, m.EeffE), Loss(m.Zo, m.EeffO), l, f),
        ], [.. Messages(model), .. reporter.Drain().Select(x => x.Message)]);
    }

    protected override IReadOnlyDictionary<string, double> SynthesizeCore(LineCalcValues v, string? adjust)
    {
        double ze = v.Positive("Ze"), zo = v.Positive("Zo"), f = v.Positive("F"), phase = v.NotNegative("Phase");
        if (!(ze > zo)) throw Refuse("modes-reversed", "Ze must be greater than Zo.");
        int n = Strips(v);
        var s = v.Substrate();
        double min = Math.Log(MinOverH * s.HMeters), max = Math.Log(MaxOverH * s.HMeters);
        (double Mean, double Ratio) Error(double x, double y)
        {
            var m = ModesOf(n, Math.Exp(x), Math.Exp(y), s);
            return (0.5 * Math.Log(m.Ze * m.Zo / (ze * zo)), Math.Log(m.Ze / m.Zo / (ze / zo)));
        }
        var (lnW, lnS, miss) = Broyden(Error, Math.Log(s.HMeters), Math.Log(s.HMeters / 2), min, max);
        if (!(miss < 1e-5))
            throw Refuse("array-unreached", "No {n} strips alike reach Ze = {ze} Ω and Zo = {zo} Ω here, with W and S from H/20 to 20·H. " +
                "Bring Ze and Zo closer together, or change H.", ("n", n), ("ze", Digits(ze)), ("zo", Digits(zo)));
        double width = Math.Exp(lnW), gap = Math.Exp(lnS);
        var found = ModesOf(n, width, gap, s);
        return new Dictionary<string, double> { ["W"] = width, ["S"] = gap, ["L"] = LengthM((found.EeffE + found.EeffO) / 2, phase, f) };
    }

    private static Modes ModesOf(int n, double w, double gap, MicrostripSubstrate s)
    {
        var section = MicrostripMultiLineModel.Solve(Alike(n, w), Alike(n - 1, gap), s);
        int mid = (n - 1) / 2;
        double ce = 0, ce0 = 0, co = 0, co0 = 0;
        for (int k = 0; k < n; k++)
        {
            int sign = (k - mid) % 2 == 0 ? 1 : -1;
            (ce, ce0) = (ce + section.C[mid, k], ce0 + section.C0[mid, k]);
            (co, co0) = (co + sign * section.C[mid, k], co0 + sign * section.C0[mid, k]);
        }
        static double Z(double c, double c0) => 1 / (MicrostripLoss.SpeedOfLight * Math.Sqrt(c * c0));
        return new Modes(Z(ce, ce0), Z(co, co0), ce / ce0, co / co0, section);
    }

    private static int Strips(LineCalcValues v) => v["N"] is >= 2 and <= MaxStrips and var n && n == Math.Floor(n)
        ? (int)n : throw Refuse("strips", "N is a whole number of strips from 2 to {max}.", ("max", MaxStrips));
    private static double[] Alike(int count, double value) => [.. Enumerable.Repeat(value, count)];
}
