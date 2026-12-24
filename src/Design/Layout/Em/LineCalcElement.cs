// What Tools ▸ Line Calculator can calculate: every line and microstrip part whose dimensions follow from an electrical answer,
// each as its boxes and its two directions. The window knows no part by name; a new part is a new LineCalcElement.
//
// Every number is the part's OWN model or the synthesis the schematic's planned parts use, so a part sized here simulates
// as sized. A part that is a uniform line has a second answer beside it, a field solve of its cross-section (LineCalcElement.Field.cs),
// which also takes what the model leaves out: a solder mask, a second layer, etch. Not here: parts that already take electrical parameters and size themselves (dividers, couplers, MDLY,
// MKLOPF), and junctions (MBEND, MMITER, MTEE, MCROSS), whose widths are their lines'.

using System.Globalization;
using CircuitRF.Core.Devices;
using CircuitRF.Core.Devices.Coupled;
using CircuitRF.Core.Devices.Microstrip;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Diagnostics;
using CircuitRF.Engine.Mom.LineSolver;
using static CircuitRF.Design.Layout.Em.TransmissionLineException;

namespace CircuitRF.Design.Layout.Em;

public enum LineCalcPart
{
    Microstrip, Curve, Taper, RadialStub, Gap, CoupledMicrostrip, BroadsideMicrostrip, CoupledArray,
    Coplanar, GroundedCoplanar, CoupledGroundedCoplanar, Stripline, OffsetStripline, CoupledStripline, BroadsideStripline, Coaxial,
    GroundedStripline, CoupledGroundedStripline, CoupledCoplanar,
}

/// <summary>What a number is, which decides the units it can be shown in.</summary>
public enum LineCalcQuantity { Length, Frequency, Angle, Impedance, Decibel, Number, Count, Conductivity, Capacitance, Percent }

/// <summary>One box. Values are base SI, angles in degrees.</summary>
public sealed record LineCalcBox(string Key, string Label, LineCalcQuantity Quantity, double Default);

/// <summary>One line of the results.</summary>
public sealed record LineCalcReading(string Label, double Value, LineCalcQuantity Quantity)
{
    /// <summary>The value as shown, lengths in the unit named; null for one that is not a number.</summary>
    public string? Text(string unitName, double unitMetres)
    {
        var c = CultureInfo.InvariantCulture;
        if (!double.IsFinite(Value)) return null;
        return Quantity switch
        {
            LineCalcQuantity.Length => (Value / unitMetres).ToString(Label.StartsWith("Shield", StringComparison.Ordinal) ? "G4" : "G6", c) + " " + unitName,
            LineCalcQuantity.Angle => Value.ToString("F2", c) + "°",
            LineCalcQuantity.Impedance => (Math.Abs(Value) < 0.005 ? 0 : Value).ToString("F2", c) + " Ω",
            LineCalcQuantity.Decibel => Value.ToString("F4", c) + " dB",
            LineCalcQuantity.Percent => (100 * Value).ToString("+0.00;−0.00;0.00", c) + " %",
            LineCalcQuantity.Capacitance => (Value * 1e12).ToString("F4", c) + " pF",
            _ => Value.ToString("F4", c),
        };
    }
}

/// <summary>What a part's dimensions give: a value for each electrical box, and the rows to show.</summary>
public sealed record LineCalcAnswer(
    IReadOnlyDictionary<string, double> Electrical, IReadOnlyList<LineCalcReading> Readings, IReadOnlyList<string> Warnings);

/// <summary>The boxes' numbers by key. Reading one that was not given is an error the user sees.</summary>
public sealed class LineCalcValues(IReadOnlyDictionary<string, double> values)
{
    public IEnumerable<string> Keys => values.Keys;

    public double this[string key] =>
        values.TryGetValue(key, out double v) ? v : throw Refuse("missing", "{name} is needed.", ("name", key));
    public double Or(string key, double fallback) => values.TryGetValue(key, out double v) ? v : fallback;

    public double Positive(string key) =>
        this[key] is > 0 and < double.PositiveInfinity and var v ? v : throw Refuse("not-positive", "{name} must be greater than zero.", ("name", key));
    public double Finite(string key) =>
        this[key] is var v && double.IsFinite(v) ? v : throw Refuse("not-a-number", "{name} must be a number.", ("name", key));
    public double NotNegative(string key) =>
        this[key] is >= 0 and < double.PositiveInfinity and var v ? v : throw Refuse("negative", "{name} cannot be negative.", ("name", key));

    public MicrostripSubstrate Substrate() => new(Positive("H"), NotNegative("T"), Er(), Positive("Sigma"), NotNegative("TanD"));
    public double Er() => this["Er"] is >= 1 and var er ? er : throw Refuse("er-below-one", "εr must be 1 or more.");
}

public abstract partial class LineCalcElement(LineCalcPart part, string label)
{
    /// <summary>The window's name, and who a part's own refusals and warnings name.</summary>
    public const string ToolName = "Line Calculator";

    public LineCalcPart Part { get; } = part;
    public string Label { get; } = label;

    /// <summary>A shape drawn on the board, where the others are a line of one cross-section.</summary>
    public bool IsPlanarShape => Part is LineCalcPart.Curve or LineCalcPart.Taper or LineCalcPart.RadialStub or LineCalcPart.Gap;

    public abstract IReadOnlyList<LineCalcBox> Physical { get; }
    public abstract IReadOnlyList<LineCalcBox> Electrical { get; }
    public virtual IReadOnlyList<LineCalcBox> Substrate => MicrostripBoxes;

    /// <summary>The dimensions the user may choose between for synthesis to change, the usual one first; empty when there
    /// is no choice.</summary>
    public virtual IReadOnlyList<string> Adjustable => [];

    /// <summary>What a choice of <see cref="Adjustable"/> is called.</summary>
    public string AdjustLabel(string key) => key.Contains(',') ? key.Replace(",", " and ") : Physical.First(b => b.Key == key).Label;

    /// <summary>The electrical boxes synthesis reads.</summary>
    public virtual IReadOnlyList<string> Targets(string? adjust) => [.. Electrical.Select(b => b.Key)];

    /// <summary>The part's own model is a solve of its cross-section, which takes from tenths of a second to seconds.</summary>
    public virtual bool FieldSolved => false;

    /// <summary>The dimensions that keep their impedance when the substrate's height changes with them.</summary>
    public virtual IReadOnlyList<string> ScalesWithHeight =>
        Substrate.Any(b => b.Key == "H") ? [.. Physical.Select(b => b.Key).Where(k => k is "W" or "W1" or "W2" or "S" or "G")] : [];

    /// <summary>The boxes synthesis writes, so that needs no starting value for.</summary>
    public abstract IReadOnlyList<string> Solved(string? adjust);

    /// <summary>Dimensions to electrical. Throws <see cref="TransmissionLineException"/> for a part that cannot exist.</summary>
    public LineCalcAnswer Analyze(LineCalcValues v) => Guard(() => AnalyzeCore(v));

    /// <summary>Electrical to dimensions: a value for each of <see cref="Solved"/>.</summary>
    public IReadOnlyDictionary<string, double> Synthesize(LineCalcValues v, string? adjust = null) => Guard(() => SynthesizeCore(v, adjust));

    /// <summary>The electrical boxes that restate the one just <paramref name="edited"/>; a null value has no meaning yet.</summary>
    public virtual IReadOnlyDictionary<string, double?> Restate(LineCalcValues v, string edited) => new Dictionary<string, double?>();

    protected abstract LineCalcAnswer AnalyzeCore(LineCalcValues v);
    protected abstract IReadOnlyDictionary<string, double> SynthesizeCore(LineCalcValues v, string? adjust);

    /// <summary>What a part or the solver refuses, as the one exception a caller shows. The solver's own word for a cross-section whose matrices came out
    /// impossible is an <see cref="InvalidOperationException"/>: metal far thinner than the cells on its faces, mostly.</summary>
    public static T Guard<T>(Func<T> work)
    {
        try { return work(); }
        catch (ParameterRefusalException e) when (e.Diagnostic is { } why) { throw new TransmissionLineException(why); }
        catch (InvalidOperationException e) when (e.GetType() == typeof(InvalidOperationException)) { throw Unsolved(); }
        catch (Exception e) when (e is ArgumentException or ParameterRefusalException) { throw Refuse("part-refused", "{why}", ("why", e.Message)); }
    }

    protected static TransmissionLineException Unsolved() =>
        Refuse("cross-section-unsolved", "The field solver has no answer for these dimensions: the metal is too thin, or a gap too small, for the rest.");

    // ── shared boxes and small arithmetic ───────────────────────────────────────────────────────

    protected const double DbPerNeper = 8.685889638065035;

    protected static readonly LineCalcBox
        Frequency = new("F", "Frequency", LineCalcQuantity.Frequency, 2.4e9),
        Er = new("Er", "εr", LineCalcQuantity.Number, 4.4),
        TanD = new("TanD", "tan δ", LineCalcQuantity.Number, 0.02),
        Height = new("H", "H, height", LineCalcQuantity.Length, 1.6e-3),
        Thickness = new("T", "T, metal thickness", LineCalcQuantity.Length, 35e-6),
        Sigma = new("Sigma", "Conductivity", LineCalcQuantity.Conductivity, 5.8e7),
        Phase = new("Phase", "Phase", LineCalcQuantity.Angle, 90),
        Z0 = new("Z0", "Z0", LineCalcQuantity.Impedance, 50);

    protected static readonly IReadOnlyList<LineCalcBox> MicrostripBoxes = [Frequency, Er, TanD, Height, Thickness, Sigma];

    protected static readonly IReadOnlyList<LineCalcBox> StriplineBoxes =
        [Frequency, Er, TanD, Length("Ha", "Ha, to top plane", 0.2e-3), Length("Hb", "Hb, to bottom plane", 0.2e-3), Thickness, Sigma];

    protected static LineCalcBox Length(string key, string label, double metres) => new(key, label, LineCalcQuantity.Length, metres);
    protected static double PhaseDeg(double eeff, double lengthM, double f) => PlanarLineAngle.AngleRad(eeff, lengthM, f) * 180 / Math.PI;
    protected static double LengthM(double eeff, double phaseDeg, double f) => PlanarLineAngle.LengthMeters(eeff, phaseDeg * Math.PI / 180, f);
    protected static TransmissionLineSpec Mlin(double w, MicrostripSubstrate s) =>
        new(TransmissionLineKind.Microstrip, w, 0, 0, s.HMeters, s.TMeters, s.EpsR, s.TanD, s.SigmaSPerM);
    protected static double MlinWidth(double z0, double f, MicrostripSubstrate s) =>
        TransmissionLineCalc.Synthesize(Mlin(s.HMeters, s), f, z0, LineDimension.Width).W;
    protected static IReadOnlyList<string> Messages(IReportsWarnings model) => [.. model.DrainWarnings().Select(w => w.Message)];
}

public static class LineCalcElements
{
    /// <summary>The lines, microstrip first, then the shapes (<see cref="LineCalcElement.IsPlanarShape"/>).</summary>
    public static IReadOnlyList<LineCalcElement> All { get; } =
    [
        new SingleLineElement(LineCalcPart.Microstrip, "Microstrip line (MLIN)", TransmissionLineKind.Microstrip),
        new CoupledMicrostripElement(),
        new BroadsideElement(stripline: false),
        new CoupledArrayElement(),
        new SingleLineElement(LineCalcPart.Coplanar, "Coplanar, no ground below (CPW)", TransmissionLineKind.Coplanar),
        new SingleLineElement(LineCalcPart.GroundedCoplanar, "Grounded coplanar (CPWG)", TransmissionLineKind.GroundedCoplanar),
        new CoupledPlanarElement(LineCalcPart.CoupledGroundedCoplanar, "Coupled coplanar (CPWGCLIN)"),
        new CoupledPlanarElement(LineCalcPart.CoupledCoplanar, "Coupled coplanar, no ground below (CPWCLIN)"),
        new SingleLineElement(LineCalcPart.Stripline, "Stripline (SLIN)", TransmissionLineKind.Stripline),
        new SingleLineElement(LineCalcPart.OffsetStripline, "Stripline, off centre (SLIN)", TransmissionLineKind.Stripline, offset: true),
        new CoupledPlanarElement(LineCalcPart.CoupledStripline, "Coupled stripline (SCLIN)"),
        new BroadsideElement(stripline: true),
        new SingleLineElement(LineCalcPart.GroundedStripline, "Stripline, coplanar grounds (GSLIN)", TransmissionLineKind.GroundedStripline, offset: true),
        new CoupledPlanarElement(LineCalcPart.CoupledGroundedStripline, "Coupled stripline, coplanar grounds (GSCLIN)"),
        new SingleLineElement(LineCalcPart.Coaxial, "Coaxial (COAX)", TransmissionLineKind.Coaxial),
        new CurveElement(),
        new TaperElement(),
        new RadialStubElement(),
        new GapElement(),
    ];

    public static LineCalcElement Of(LineCalcPart part) => All.Single(e => e.Part == part);
}

/// <summary>One line: <see cref="TransmissionLineCalc"/>'s kinds.</summary>
internal sealed class SingleLineElement(LineCalcPart part, string label, TransmissionLineKind kind, bool offset = false) : LineCalcElement(part, label)
{
    private readonly bool _coax = kind == TransmissionLineKind.Coaxial;
    private readonly bool _coplanar = kind is TransmissionLineKind.Coplanar or TransmissionLineKind.GroundedCoplanar or TransmissionLineKind.GroundedStripline;
    private readonly bool _planes = kind is TransmissionLineKind.Stripline or TransmissionLineKind.GroundedStripline;

    public override IReadOnlyList<LineCalcBox> Physical { get; } = kind switch
    {
        TransmissionLineKind.Coaxial => [Length("W", "Inner diameter", 3e-3), Length("D", "Outer diameter", 10e-3), Length("Offset", "Pin offset", 0), Length("L", "L, length", 17e-3)],
        TransmissionLineKind.Coplanar or TransmissionLineKind.GroundedCoplanar =>
            [Length("W", "W, width", 3e-3), Length("G", "G, gap", 0.4e-3), Length("L", "L, length", 17e-3)],
        TransmissionLineKind.GroundedStripline => [Length("W", "W, width", 0.12e-3), Length("G", "G, gap", 0.15e-3), Length("L", "L, length", 17e-3)],
        _ => [Length("W", "W, width", kind == TransmissionLineKind.Stripline ? offset ? 0.14e-3 : 0.6e-3 : 3e-3), Length("L", "L, length", 17e-3)],
    };

    public override IReadOnlyList<LineCalcBox> Electrical => [Z0, Phase];

    public override IReadOnlyList<LineCalcBox> Substrate { get; } = kind switch
    {
        TransmissionLineKind.Coaxial => [Frequency, Er, TanD, Sigma],
        TransmissionLineKind.Stripline or TransmissionLineKind.GroundedStripline when offset => StriplineBoxes,
        TransmissionLineKind.Stripline => [Frequency, Er, TanD, Height with { Label = "H, between planes" }, Length("Offset", "Offset, up from the middle", 0), Thickness, Sigma],
        _ => MicrostripBoxes,
    };

    public override IReadOnlyList<string> Adjustable => _coax ? ["W", "D"] : _coplanar ? ["W", "G"] : [];
    public override IReadOnlyList<string> Solved(string? adjust) => [adjust ?? "W", "L"];

    protected override LineCalcAnswer AnalyzeCore(LineCalcValues v)
    {
        double f = v["F"], l = v.NotNegative("L");
        return Answer(TransmissionLineCalc.Analyze(Spec(v), f), l);
    }

    private static LineCalcAnswer Answer(TransmissionLineResult r, double l) =>
        new(new Dictionary<string, double> { ["Z0"] = r.Z0, ["Phase"] = r.PhaseDeg(l) },
        [
            new("Z0", r.Z0, LineCalcQuantity.Impedance), new("Phase", r.PhaseDeg(l), LineCalcQuantity.Angle),
            new("Effective εr", r.Eeff, LineCalcQuantity.Number), new("Quarter wave", r.WavelengthM / 4, LineCalcQuantity.Length),
            new("Loss over the length", r.LossDbPerM * l, LineCalcQuantity.Decibel),
        ], r.Warnings);

    public override bool HasField => true;
    public override LineDetailUse Details => _coax ? LineDetailUse.Round : _planes ? LineDetailUse.OtherAbove
        : LineDetailUse.Cover | LineDetailUse.LowerLayer | (kind == TransmissionLineKind.Coplanar ? 0 : LineDetailUse.Cutout);

    protected override LineCrossSection SectionCore(LineCalcValues v, LineBoardDetails d)
    {
        double w = v.Positive("W");
        if (_coax)
        {
            TransmissionLineCalc.Analyze(Spec(v), v.Positive("F"));   // refuses a pin that does not fit
            return LineCrossSection.Coaxial(new(0, 0, v.Er(), v.NotNegative("TanD"), v.Positive("Sigma"), v.Positive("F")), d, w, v.Positive("D"), v.NotNegative("Offset"));
        }
        double? g = _coplanar ? v.Positive("G") : null;
        if (!_planes)
            return LineCrossSection.Planar(Board(v, v.Positive("H")), d, w, null, g, kind != TransmissionLineKind.Coplanar, null, ("H", ""));
        if (offset)
            return LineCrossSection.Planar(Board(v, v.Positive("Hb")), d, w, null, g, true, v.Positive("Ha"), ("Hb", "Ha"));
        var (below, above) = Between(v);
        return LineCrossSection.Planar(Board(v, below), d, w, null, null, true, above, ("Hb", "Ha"), midway: true);
    }

    /// <summary>The dielectric under and over a strip that is measured from the middle of its planes.</summary>
    private static (double Below, double Above) Between(LineCalcValues v)
    {
        double half = (v.Positive("H") - v.NotNegative("T")) / 2, off = v.Finite("Offset");
        if (!(half > 0)) throw Refuse("strip-too-thick", "T must be smaller than H, the distance between the planes.");
        if (!(Math.Abs(off) < half)) throw Refuse("strip-in-plane", "Offset puts the strip in a plane.");
        return (half + off, half - off);
    }

    protected override LineCalcAnswer FieldAnswer(LineFieldPoint p, LineCalcValues v, IReadOnlyList<string> warnings) =>
        Answer(new TransmissionLineResult(p.ZMag, p.Eeff, p.AlphaTotalDbPerM, p.FreqHz, warnings), v.NotNegative("L"));

    protected override IReadOnlyDictionary<string, double> SynthesizeCore(LineCalcValues v, string? adjust)
    {
        double phase = v.NotNegative("Phase"), f = v["F"];
        string key = adjust ?? "W";
        var found = TransmissionLineCalc.Synthesize(Spec(v), f, v["Z0"], key switch
        {
            "G" => LineDimension.Gap, "D" => LineDimension.OuterDiameter, _ => LineDimension.Width,
        });
        return new Dictionary<string, double>
        {
            [key] = key switch { "G" => found.G, "D" => found.D, _ => found.W },
            ["L"] = TransmissionLineCalc.Analyze(found, f).LengthM(phase),
        };
    }

    private TransmissionLineSpec Spec(LineCalcValues v) => new(kind, v.Or("W", 0), v.Or("G", 0), v.Or("D", 0),
        offset ? v.Positive("Ha") + v.Positive("Hb") + v.NotNegative("T") : v.Or("H", 0), v.Or("T", 0), v["Er"], v["TanD"], v["Sigma"],
        offset ? v.Positive("Hb") : kind == TransmissionLineKind.Stripline && v["Offset"] != 0 ? Between(v).Below : null, _coax ? v.Or("Offset", 0) : 0);
}

/// <summary>MCURVE: the line's Z0 from its width, and its phase over the effective arc (<see cref="MicrostripCurve"/>).</summary>
internal sealed class CurveElement() : LineCalcElement(LineCalcPart.Curve, "Curved line (MCURVE)")
{
    public override IReadOnlyList<LineCalcBox> Physical { get; } =
        [Length("W", "W, width", 3e-3), Length("R", "R, centre-line radius", 11.5e-3), new("Angle", "Angle turned", LineCalcQuantity.Angle, 90)];
    public override IReadOnlyList<LineCalcBox> Electrical => [Z0, Phase];
    public override IReadOnlyList<string> Solved(string? adjust) => ["W", "R"];

    protected override LineCalcAnswer AnalyzeCore(LineCalcValues v)
    {
        double w = v.Positive("W"), radius = v.Positive("R"), angle = v.Positive("Angle"), f = v.Positive("F");
        MicrostripCurve.Validate(w, radius, angle);
        var reporter = new MicrostripValidityReporter(ToolName);
        MicrostripCurve.ReportValidity(w, radius, reporter);
        var r = TransmissionLineCalc.Analyze(Mlin(w, v.Substrate()), f);
        double l = MicrostripCurve.ElectricalLength(radius, w, angle);
        return new(new Dictionary<string, double> { ["Z0"] = r.Z0, ["Phase"] = r.PhaseDeg(l) },
        [
            new("Z0", r.Z0, LineCalcQuantity.Impedance), new("Phase", r.PhaseDeg(l), LineCalcQuantity.Angle),
            new("Effective εr", r.Eeff, LineCalcQuantity.Number), new("Electrical length", l, LineCalcQuantity.Length),
            new("Centre-line length", MicrostripCurve.CentreLineLength(radius, angle), LineCalcQuantity.Length),
            new("Loss over the length", r.LossDbPerM * l, LineCalcQuantity.Decibel),
        ], [.. r.Warnings, .. reporter.Drain().Select(m => m.Message)]);
    }

    protected override IReadOnlyDictionary<string, double> SynthesizeCore(LineCalcValues v, string? adjust)
    {
        double angle = v.Positive("Angle"), f = v.Positive("F"), phase = v.NotNegative("Phase");
        var s = v.Substrate();
        double w = MlinWidth(v["Z0"], f, s);
        double l = TransmissionLineCalc.Analyze(Mlin(w, s), f).LengthM(phase);
        double radius = l / (angle * Math.PI / 180) - MicrostripCurve.EffectiveRadiusOffsetPerWidth * w;
        MicrostripCurve.Validate(w, radius, angle);
        return new Dictionary<string, double> { ["W"] = w, ["R"] = radius };
    }
}

/// <summary>MTAPER: the impedance at each end, and the phase along the linear width profile between them.</summary>
internal sealed class TaperElement() : LineCalcElement(LineCalcPart.Taper, "Linear taper (MTAPER)")
{
    private const int Slices = 32;

    public override IReadOnlyList<LineCalcBox> Physical { get; } =
        [Length("W1", "W1, width at pin 1", 3e-3), Length("W2", "W2, width at pin 2", 0.7e-3), Length("L", "L, length", 17e-3)];
    public override IReadOnlyList<LineCalcBox> Electrical { get; } =
        [new("Z1", "Z1, at pin 1", LineCalcQuantity.Impedance, 50), new("Z2", "Z2, at pin 2", LineCalcQuantity.Impedance, 100), Phase];
    public override IReadOnlyList<string> Solved(string? adjust) => ["W1", "W2", "L"];

    protected override LineCalcAnswer AnalyzeCore(LineCalcValues v)
    {
        double w1 = v.Positive("W1"), w2 = v.Positive("W2"), l = v.NotNegative("L"), f = v.Positive("F");
        var s = v.Substrate();
        var (end1, end2) = (TransmissionLineCalc.Analyze(Mlin(w1, s), f), TransmissionLineCalc.Analyze(Mlin(w2, s), f));
        var (index, loss) = Mean(w1, w2, s, f);
        double phase = PhaseDeg(index * index, l, f);
        return new(new Dictionary<string, double> { ["Z1"] = end1.Z0, ["Z2"] = end2.Z0, ["Phase"] = phase },
        [
            new("Z1", end1.Z0, LineCalcQuantity.Impedance), new("Z2", end2.Z0, LineCalcQuantity.Impedance),
            new("Phase", phase, LineCalcQuantity.Angle), new("Effective εr, mean", index * index, LineCalcQuantity.Number),
            new("Loss over the length", loss * l, LineCalcQuantity.Decibel),
        ], [.. end1.Warnings.Concat(end2.Warnings).Distinct()]);
    }

    protected override IReadOnlyDictionary<string, double> SynthesizeCore(LineCalcValues v, string? adjust)
    {
        double f = v.Positive("F"), phase = v.NotNegative("Phase");
        var s = v.Substrate();
        double w1 = MlinWidth(v["Z1"], f, s), w2 = MlinWidth(v["Z2"], f, s), index = Mean(w1, w2, s, f).Index;
        return new Dictionary<string, double> { ["W1"] = w1, ["W2"] = w2, ["L"] = LengthM(index * index, phase, f) };
    }

    /// <summary>√εeff and the loss per metre averaged along the taper, slice by slice as the model cascades it.</summary>
    private static (double Index, double LossDbPerM) Mean(double w1, double w2, MicrostripSubstrate s, double f)
    {
        double index = 0, loss = 0;
        for (int i = 0; i < Slices; i++)
        {
            var r = TransmissionLineCalc.Analyze(Mlin(w1 + (w2 - w1) * (i + 0.5) / Slices, s), f);
            index += Math.Sqrt(r.Eeff) / Slices;
            loss += r.LossDbPerM / Slices;
        }
        return (index, loss);
    }
}

/// <summary>MRADIAL: the radius that gives a reactance at the feed; zero is the RF short a bias stub is for.</summary>
internal sealed class RadialStubElement() : LineCalcElement(LineCalcPart.RadialStub, "Radial stub (MRADIAL)")
{
    public override IReadOnlyList<LineCalcBox> Physical { get; } =
    [
        Length("W", "W, width at the feed", 1e-3), Length("Ro", "Ro, outer radius", 12e-3), new("Angle", "Angle", LineCalcQuantity.Angle, 60),
        new("Sides", "Sides, 1 or 2 (butterfly)", LineCalcQuantity.Count, 1),
    ];
    public override IReadOnlyList<LineCalcBox> Electrical { get; } =
        [new("X", "X at the feed (0 = RF short)", LineCalcQuantity.Impedance, 0)];
    public override IReadOnlyList<string> Solved(string? adjust) => ["Ro"];

    protected override LineCalcAnswer AnalyzeCore(LineCalcValues v)
    {
        double ro = v.Positive("Ro"), f = v.Positive("F");
        var model = Model(v, ro);
        var z = 1 / model.Admittance(f);
        return new(new Dictionary<string, double> { ["X"] = z.Imaginary },
        [
            new("Reactance", z.Imaginary, LineCalcQuantity.Impedance), new("Resistance", z.Real, LineCalcQuantity.Impedance),
            new("Inner radius, apex to feed", MicrostripRadialStub.InnerRadius(v["W"], v["Angle"]), LineCalcQuantity.Length),
        ], Messages(model));
    }

    protected override IReadOnlyDictionary<string, double> SynthesizeCore(LineCalcValues v, string? adjust)
    {
        double f = v.Positive("F"), target = v["X"];
        double X(double ro) => (1 / Model(v, ro).Admittance(f)).Imaginary;
        // X climbs with Ro from the open stub's capacitance through the short: take its first crossing.
        double lo = MicrostripRadialStub.InnerRadius(v.Positive("W"), v.Positive("Angle")) * 1.0001, first = X(lo), hi = lo;
        double limit = MicrostripLoss.SpeedOfLight / f;
        if (first > target)
            throw Refuse("stub-too-short", "The shortest stub already has {x} Ω at the feed. Ask for more, or lower W or the angle.",
                ("x", Digits(first)));
        while (X(hi) < target)
        {
            lo = hi;
            hi *= 1.03;
            if (hi > limit) throw Refuse("radius-unreached", "No radius gives {x} Ω with this W, angle and substrate.", ("x", Digits(target)));
        }
        for (int i = 0; i < 60; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (X(mid) < target) lo = mid; else hi = mid;
        }
        double found = 0.5 * (lo + hi);
        if (Math.Abs(X(found) - target) > 0.01 + 1e-3 * Math.Abs(target))
            throw Refuse("radius-unreached", "No radius gives {x} Ω with this W, angle and substrate.", ("x", Digits(target)));
        return new Dictionary<string, double> { ["Ro"] = found };
    }

    private static MicrostripRadialStubModel Model(LineCalcValues v, double ro)
    {
        double w = v.Positive("W"), angle = v.Positive("Angle"), sides = v["Sides"];
        if (sides is not (1 or 2)) throw Refuse("sides", "Sides is 1, or 2 for a butterfly.");
        if (MicrostripRadialStub.Refusal(w, ro, angle, (int)sides) is { } why) throw new TransmissionLineException(why);
        return new MicrostripRadialStubModel(w, ro, angle, (int)sides, v.Substrate(), ToolName);
    }
}

/// <summary>MGAP: the gap between two line ends and its series capacitance.</summary>
internal sealed class GapElement() : LineCalcElement(LineCalcPart.Gap, "Series gap (MGAP)")
{
    public override IReadOnlyList<LineCalcBox> Physical { get; } = [Length("W", "W, width", 3e-3), Length("S", "S, gap", 0.5e-3)];
    public override IReadOnlyList<LineCalcBox> Electrical { get; } =
        [new("Cs", "Cs, series capacitance", LineCalcQuantity.Capacitance, 0.05e-12)];
    public override IReadOnlyList<string> Solved(string? adjust) => ["S"];

    protected override LineCalcAnswer AnalyzeCore(LineCalcValues v)
    {
        double w = v.Positive("W"), gap = v.Positive("S"), f = v.Positive("F");
        var s = v.Substrate();
        var reporter = new MicrostripValidityReporter(ToolName);
        var (series, shunt) = MicrostripGap.Capacitances(w, gap, s.HMeters, s.EpsR, reporter);
        return new(new Dictionary<string, double> { ["Cs"] = series },
        [
            new("Series capacitance", series, LineCalcQuantity.Capacitance), new("Shunt capacitance, each end", shunt, LineCalcQuantity.Capacitance),
            new("Series reactance", -1 / (2 * Math.PI * f * series), LineCalcQuantity.Impedance),
            new("Z0 of the lines", TransmissionLineCalc.Analyze(Mlin(w, s), f).Z0, LineCalcQuantity.Impedance),
        ], [.. reporter.Drain().Select(m => m.Message)]);
    }

    protected override IReadOnlyDictionary<string, double> SynthesizeCore(LineCalcValues v, string? adjust)
    {
        double w = v.Positive("W"), target = v.Positive("Cs");
        var s = v.Substrate();
        double C(double gap) => MicrostripGap.Capacitances(w, gap, s.HMeters, s.EpsR).SeriesC;
        double lo = MicrostripGap.GapOverWidth.Min * w, hi = MicrostripGap.GapOverWidth.Max * w;
        if (target > C(lo) || target < C(hi))
            throw Refuse("gap-unreached", "No gap gives {c} pF at this width: S from W/10 to W, the model's range, gives {hi} to {lo} pF.",
                ("c", Digits(target * 1e12)), ("hi", Digits(C(hi) * 1e12)), ("lo", Digits(C(lo) * 1e12)));
        for (int i = 0; i < 60; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (C(mid) > target) lo = mid; else hi = mid;
        }
        // The model's two fits meet at S/W = 0.3 with a step, and a capacitance inside the step belongs to no gap
        if (Math.Abs(C(lo) / target - 1) > 1e-3)
            throw Refuse("gap-in-the-step", "{c} pF falls in the step the MGAP model has at S = 0.3·W: it goes from {lo} to {hi} pF there.",
                ("c", Digits(target * 1e12)), ("lo", Digits(C(lo) * 1e12)), ("hi", Digits(C(hi) * 1e12)));
        return new Dictionary<string, double> { ["S"] = lo };
    }
}
