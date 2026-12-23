// The charge step's settings and its recorded result, as the .cmc's Steps.Charge block carries them
// (brief-modelcomposer-8 R-mc8-1 … R-mc8-4).
//
//   "Charge": {
//     "Network":  "…",                                   the network digest the step was computed through
//     "Settings": { "DataSets": ["bias"], "Qg": { "Method": "Table", "Path": "Mean" },
//                   "Qd": { "Method": "Equation", "Template": "Angelov" }, "Anchor": [0, 0], "FlatnessLimit": 0.1,
//                   "Drift": { "Lambda": 0, "VdsZero": 0.05 },
//                   "Typed": { "Cgs": 3e-13, "Cgd": 5e-14, "Cds": 8e-14, "Cm": 0 } },
//     "Result":   { "Constituents": { "Qg": { …as model.json writes it… }, "Qd": { … } }, "Arrays": "<key>",
//                   "Anchor": [vgs, vds],
//                   "Errors": { "C11": [rms, relative], "C12": …, "C21": …, "C22": … },
//                   "PathDifference": { "Qg": …, "Qd": … }, "CdsSpread": …, "Points": n,
//                   "Typed": { "Cgs": …, "Cgd": …, "Cds": …, "Cm": … }, "Report": [ "…" ] } }
//
// Every Settings key is optional and written only when it differs from its default. As in Steps.Current, the
// constituents are recorded exactly as the .cmodel will carry them; their arrays live in
// <name>.cmc-cache/charge/<Arrays>.npy.

using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Devices.Composed.Traps;
using static CircuitRF.Design.Modeling.CmcExtrinsic;

namespace CircuitRF.Design.Modeling;

/// <summary>How a charge constituent is built (R-mc8-2). Every one is a charge function (D4).</summary>
public enum ChargeMethod { ANN, Table, Equation }

/// <summary>Which of [P1] Fig. 6.16's paths a line-integral table takes (R-mc8-2).</summary>
public enum IntegrationPath { A, B, Mean }

/// <summary>One charge's method and that method's settings.</summary>
public sealed record ChargeConstituentSettings
{
    public const double DefaultGridStep = 0.1;
    public const int DefaultMaxIterations = 3000;

    public ChargeMethod Method { get; init; } = ChargeMethod.ANN;

    /// <summary>ANN: the network, trained by adjoint (derivative) training; Table with an ANN interpolant: the
    /// interpolant's network.</summary>
    public IReadOnlyList<int> Hidden { get; init; } = CurrentConstituentSettings.DefaultHidden;
    public AnnActivation Activation { get; init; } = AnnActivation.Tanh;
    public int MaxIterations { get; init; } = DefaultMaxIterations;
    /// <summary>ANN: the most Levenberg–Marquardt steps after the L-BFGS iterations; 0 for none.</summary>
    public int FinishSteps { get; init; }

    /// <summary>Table: the grid's spacing on both axes, volts; what each capacitance is interpolated by; which path; the
    /// spline's smoothing weight λ. A network is the default interpolant: on the synthetic device through the GaN
    /// network, a table integrated over one fits C11 to 0.34 % of its range, over an RBF to 15.6 % — an RBF fitted
    /// to each capacitance alone is exact at the points but not mutually conservative between them, and the
    /// integrals carry that across the domain.</summary>
    public double GridStep { get; init; } = DefaultGridStep;
    public RegridSource Interpolant { get; init; } = RegridSource.ANN;
    public IntegrationPath Path { get; init; } = IntegrationPath.Mean;
    public double Smoothing { get; init; }

    /// <summary>Equation: a template (<see cref="ChargeTemplates"/>), or the user's own expression.</summary>
    public string? Template { get; init; }
    public string? Expression { get; init; }
    public IReadOnlyDictionary<string, EquationParameterSettings> Parameters { get; init; } =
        new Dictionary<string, EquationParameterSettings>(StringComparer.Ordinal);
    public string Algorithm { get; init; } = CurrentConstituentSettings.DefaultAlgorithm;

    private static readonly string[] Keys =
        ["Method", "Hidden", "Activation", "MaxIterations", "FinishSteps", "GridStep", "Interpolant", "Path", "Smoothing", "Template",
         "Expression", "Parameters", "Algorithm"];
    private static readonly string[] ParameterKeys = ["Value", "Min", "Max", "Lock"];

    public static ChargeConstituentSettings Parse(JsonNode node, string f)
    {
        var o = Obj(node, f);
        Only(o, f, Keys);
        var parameters = new Dictionary<string, EquationParameterSettings>(StringComparer.Ordinal);
        if (o["Parameters"] is { } pn)
            foreach (var (name, value) in Obj(pn, $"{f}.Parameters"))
            {
                string g = $"{f}.Parameters.{name}";
                var e = Obj(value!, g);
                Only(e, g, ParameterKeys);
                var p = new EquationParameterSettings(Num(e, "Value", $"{g}.Value"), Num(e, "Min", $"{g}.Min"),
                                                      Num(e, "Max", $"{g}.Max"), Bool(e, "Lock", $"{g}.Lock"));
                if (p.Min is { } lo && p.Max is { } hi && !(lo < hi)) throw new CmcFormatException(g, "Min must be below Max.");
                parameters[name] = p;
            }
        var s = new ChargeConstituentSettings
        {
            Method = CurrentConstituentSettings.Enum<ChargeMethod>(o, "Method", f) ?? ChargeMethod.ANN,
            Hidden = o["Hidden"] is { } h ? CurrentConstituentSettings.HiddenOf(h, $"{f}.Hidden") : CurrentConstituentSettings.DefaultHidden,
            Activation = CurrentConstituentSettings.Enum<AnnActivation>(o, "Activation", f) ?? AnnActivation.Tanh,
            MaxIterations = (int)(Num(o, "MaxIterations", $"{f}.MaxIterations") ?? DefaultMaxIterations),
            FinishSteps = (int)(Num(o, "FinishSteps", $"{f}.FinishSteps") ?? 0),
            GridStep = Num(o, "GridStep", $"{f}.GridStep") ?? DefaultGridStep,
            Interpolant = CurrentConstituentSettings.Enum<RegridSource>(o, "Interpolant", f) ?? RegridSource.ANN,
            Path = CurrentConstituentSettings.Enum<IntegrationPath>(o, "Path", f) ?? IntegrationPath.Mean,
            Smoothing = Num(o, "Smoothing", $"{f}.Smoothing") ?? 0,
            Template = Str(o, "Template", $"{f}.Template", required: false),
            Expression = Str(o, "Expression", $"{f}.Expression", required: false),
            Parameters = parameters,
            Algorithm = Str(o, "Algorithm", $"{f}.Algorithm", required: false) ?? CurrentConstituentSettings.DefaultAlgorithm,
        };
        if (s.MaxIterations < 1) throw new CmcFormatException($"{f}.MaxIterations", "it is below 1.");
        if (s.FinishSteps < 0) throw new CmcFormatException($"{f}.FinishSteps", "it is negative.");
        if (!(s.GridStep > 0)) throw new CmcFormatException($"{f}.GridStep", "it is not a positive step in volts.");
        if (s.Smoothing < 0) throw new CmcFormatException($"{f}.Smoothing", "it is negative.");
        if (!CurrentConstituentSettings.Algorithms.Contains(s.Algorithm))
            throw new CmcFormatException($"{f}.Algorithm", $"'{s.Algorithm}' is not {string.Join(", ", CurrentConstituentSettings.Algorithms)}.");
        return s;
    }

    public JsonNode ToJson()
    {
        var o = new JsonObject();
        if (Method != ChargeMethod.ANN) o["Method"] = Method.ToString();
        if (!Hidden.SequenceEqual(CurrentConstituentSettings.DefaultHidden)) o["Hidden"] = new JsonArray([.. Hidden.Select(w => (JsonNode)w)]);
        if (Activation != AnnActivation.Tanh) o["Activation"] = Activation.ToString();
        if (MaxIterations != DefaultMaxIterations) o["MaxIterations"] = MaxIterations;
        if (FinishSteps != 0) o["FinishSteps"] = FinishSteps;
        if (GridStep != DefaultGridStep) o["GridStep"] = GridStep;
        if (Interpolant != RegridSource.ANN) o["Interpolant"] = Interpolant.ToString();
        if (Path != IntegrationPath.Mean) o["Path"] = Path.ToString();
        if (Smoothing != 0) o["Smoothing"] = Smoothing;
        if (Template is not null) o["Template"] = Template;
        if (Expression is not null) o["Expression"] = Expression;
        if (Parameters.Count > 0)
        {
            var po = new JsonObject();
            foreach (var (name, p) in Parameters.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                var e = new JsonObject();
                if (p.Value is { } v) e["Value"] = v;
                if (p.Min is { } lo) e["Min"] = lo;
                if (p.Max is { } hi) e["Max"] = hi;
                if (p.Lock) e["Lock"] = true;
                po[name] = e;
            }
            o["Parameters"] = po;
        }
        if (Algorithm != CurrentConstituentSettings.DefaultAlgorithm) o["Algorithm"] = Algorithm;
        return o;
    }
}

/// <summary>
/// [I11]'s drift-charge decomposition (R-mc8-3), an advanced option that replaces both charges' methods. Offered only
/// once the current step has run: the drift charge reads its fitted <c>Id</c>.
/// </summary>
public sealed record DriftChargeSettings
{
    public const double DefaultVdsZero = 0.05;

    /// <summary>The charge-partition factor λ; [I11] found 0 consistent with data.</summary>
    public double Lambda { get; init; }
    /// <summary>The points whose |vds| is at most this are the <c>Vds = 0</c> points the depletion charges are fitted to
    /// ([I11] §III, [P1] eq. 6.43), volts.</summary>
    public double VdsZero { get; init; } = DefaultVdsZero;
    public IReadOnlyList<int> Hidden { get; init; } = CurrentConstituentSettings.DefaultHidden;
    public int MaxIterations { get; init; } = ChargeConstituentSettings.DefaultMaxIterations;

    private static readonly string[] Keys = ["Lambda", "VdsZero", "Hidden", "MaxIterations"];

    public static DriftChargeSettings Parse(JsonNode node, string f)
    {
        var o = Obj(node, f);
        Only(o, f, Keys);
        var s = new DriftChargeSettings
        {
            Lambda = Num(o, "Lambda", $"{f}.Lambda") ?? 0,
            VdsZero = Num(o, "VdsZero", $"{f}.VdsZero") ?? DefaultVdsZero,
            Hidden = o["Hidden"] is { } h ? CurrentConstituentSettings.HiddenOf(h, $"{f}.Hidden") : CurrentConstituentSettings.DefaultHidden,
            MaxIterations = (int)(Num(o, "MaxIterations", $"{f}.MaxIterations") ?? ChargeConstituentSettings.DefaultMaxIterations),
        };
        if (!(s.Lambda is >= 0 and <= 1)) throw new CmcFormatException($"{f}.Lambda", "the partition factor is between 0 and 1.");
        if (!(s.VdsZero > 0)) throw new CmcFormatException($"{f}.VdsZero", "it is not a positive voltage.");
        if (s.MaxIterations < 1) throw new CmcFormatException($"{f}.MaxIterations", "it is below 1.");
        return s;
    }

    public JsonNode ToJson()
    {
        var o = new JsonObject();
        if (Lambda != 0) o["Lambda"] = Lambda;
        if (VdsZero != DefaultVdsZero) o["VdsZero"] = VdsZero;
        if (!Hidden.SequenceEqual(CurrentConstituentSettings.DefaultHidden)) o["Hidden"] = new JsonArray([.. Hidden.Select(w => (JsonNode)w)]);
        if (MaxIterations != ChargeConstituentSettings.DefaultMaxIterations) o["MaxIterations"] = MaxIterations;
        return o;
    }
}

/// <summary>
/// Constant capacitances typed rather than fitted (brief-modelcomposer-18 R-mc18-1), in the circuit set a datasheet gives:
/// <c>Cgd = Crss</c>, <c>Cgs = Ciss − Crss</c>, <c>Cds = Coss − Crss</c>. Each defaults to 0, and all four at 0 is a model
/// whose small-signal and harmonic-balance behaviour is the currents' alone. The charges they make are MC-17's Linear
/// constituents, through <see cref="Matrix"/>.
/// </summary>
public sealed record TypedCharges(double Cgs = 0, double Cgd = 0, double Cds = 0, double Cm = 0)
{
    private static readonly string[] Keys = ["Cgs", "Cgd", "Cds", "Cm"];

    /// <summary>The datasheet relations, as the window's fields and the user page state them.</summary>
    public const string Datasheet = "Cgd = Crss, Cgs = Ciss − Crss, Cds = Coss − Crss";

    /// <summary>The matrix the Linear charges take (R-mc17-1's relations read backwards): <c>C11 = Cgs + Cgd</c>,
    /// <c>C12 = −Cgd</c>, <c>C21 = Cm − Cgd</c>, <c>C22 = Cds + Cgd</c>.</summary>
    public (double C11, double C12, double C21, double C22) Matrix => (Cgs + Cgd, -Cgd, Cm - Cgd, Cds + Cgd);

    public bool IsZero => Cgs == 0 && Cgd == 0 && Cds == 0 && Cm == 0;

    /// <summary><c>Cgs 300 fF, Cgd 50 fF, Cds 80 fF, Cm 0 F</c>.</summary>
    public string Text =>
        $"Cgs {ConservationCheck.Si(Cgs, "F")}, Cgd {ConservationCheck.Si(Cgd, "F")}, Cds {ConservationCheck.Si(Cds, "F")}, Cm {ConservationCheck.Si(Cm, "F")}";

    /// <summary>The three two-terminal capacitances are physical and never negative; <c>Cm</c>, a transcapacitance, has
    /// either sign.</summary>
    public static TypedCharges Parse(JsonNode node, string f)
    {
        var o = Obj(node, f);
        Only(o, f, Keys);
        var t = new TypedCharges(Num(o, "Cgs", $"{f}.Cgs") ?? 0, Num(o, "Cgd", $"{f}.Cgd") ?? 0,
                                 Num(o, "Cds", $"{f}.Cds") ?? 0, Num(o, "Cm", $"{f}.Cm") ?? 0);
        foreach (var (k, v) in new[] { ("Cgs", t.Cgs), ("Cgd", t.Cgd), ("Cds", t.Cds), ("Cm", t.Cm) })
            if (!double.IsFinite(v)) throw new CmcFormatException($"{f}.{k}", "it is not a finite number of farads.");
        foreach (var (k, v) in new[] { ("Cgs", t.Cgs), ("Cgd", t.Cgd), ("Cds", t.Cds) })
            if (v < 0) throw new CmcFormatException($"{f}.{k}", "it is negative.");
        return t;
    }

    public JsonNode ToJson()
    {
        var o = new JsonObject();
        if (Cgs != 0) o["Cgs"] = Cgs;
        if (Cgd != 0) o["Cgd"] = Cgd;
        if (Cds != 0) o["Cds"] = Cds;
        if (Cm != 0) o["Cm"] = Cm;
        return o;
    }
}

/// <summary>Which temperature the charges take as an input: the channel's, its self-heating included, or the ambient.</summary>
public enum ChargeTemperature { Channel, Ambient }

/// <summary>
/// The channel current's transit time (<c>Core.TransitTime</c>), and the part of the channel after it
/// (<c>Core.TransitResistance</c>, Ω at the base periphery and 25 °C, and its slope, Ω/°C). A charge-step setting because the
/// measured C21 and C22 hold the delay, as −τ·gm and −τ·gds: <c>Qd</c> is fitted to what is left once it is taken out.
/// </summary>
public sealed record ChannelTransit(double Time, double Resistance = 0, double ResistanceSlope = 0)
{
    private static readonly string[] Keys = ["Time", "Resistance", "ResistanceSlope"];

    /// <summary><c>5 ps behind 4 Ω</c>.</summary>
    public string Text => ConservationCheck.Si(Time, "s") + (Resistance == 0 && ResistanceSlope == 0 ? ""
        : $" behind {Resistance.ToString("G4", CultureInfo.InvariantCulture)} Ω"
          + (ResistanceSlope == 0 ? "" : $" ({ResistanceSlope.ToString("+0.####;-0.####", CultureInfo.InvariantCulture)} Ω/°C)"));

    public static ChannelTransit Parse(JsonNode node, string f)
    {
        var o = Obj(node, f);
        Only(o, f, Keys);
        var t = new ChannelTransit(Num(o, "Time", $"{f}.Time") ?? throw new CmcFormatException($"{f}.Time", "it is missing."),
                                   Num(o, "Resistance", $"{f}.Resistance") ?? 0, Num(o, "ResistanceSlope", $"{f}.ResistanceSlope") ?? 0);
        if (!(double.IsFinite(t.Time) && t.Time > 0)) throw new CmcFormatException($"{f}.Time", "it is not a positive time in seconds.");
        if (!(double.IsFinite(t.Resistance) && t.Resistance >= 0)) throw new CmcFormatException($"{f}.Resistance", "it is not a resistance in ohms, 0 or more.");
        if (!double.IsFinite(t.ResistanceSlope)) throw new CmcFormatException($"{f}.ResistanceSlope", "it is not a number of ohms per °C.");
        return t;
    }

    public JsonNode ToJson()
    {
        var o = new JsonObject { ["Time"] = Time };
        if (Resistance != 0) o["Resistance"] = Resistance;
        if (ResistanceSlope != 0) o["ResistanceSlope"] = ResistanceSlope;
        return o;
    }
}

/// <summary>The charge step's settings (R-mc8-1 … R-mc8-3), each with its stated default.</summary>
public sealed record ChargeFitSettings
{
    public const double DefaultFlatnessLimit = 0.1;

    /// <summary>The S-parameter sets the capacitances come from; empty takes every set with intrinsic S data.</summary>
    public IReadOnlyList<string> DataSets { get; init; } = [];
    public ChargeConstituentSettings Qg { get; init; } = new();
    public ChargeConstituentSettings Qd { get; init; } = new();
    /// <summary>Where <c>Qg = Qd = 0</c> ([P1] §6.3.4's arbitrary constant); null takes <c>vgs = vds = 0</c>, or the data
    /// point nearest it when it lies outside the data.</summary>
    public (double Vgs, double Vds)? Anchor { get; init; }
    /// <summary>A point whose worse diagonal flatness (<c>C11</c> or <c>C22</c>, MC-4's spread ÷ mean over the band) exceeds
    /// this weighs <c>(limit/flatness)²</c>; the diagonals never cross zero, so their flatness is always defined.</summary>
    public double FlatnessLimit { get; init; } = DefaultFlatnessLimit;
    /// <summary>Null: an ANN <c>Qg</c> is trained to C12 (−Cgd) in farads, so the few biases where Cgd is largest decide it.
    /// Set: to C12's own value down to this fraction of the largest |C12|, and to that floor below it.</summary>
    public double? C12Floor { get; init; }
    /// <summary>An ANN <c>Qg</c> takes the trap states too, as <c>Qd</c> does, when pulsed S-parameters give them levels.</summary>
    public bool TrappedQg { get; init; }
    /// <summary>The temperature an ANN charge takes with S data at two or more: the channel's (<c>T</c>) or the ambient
    /// (<c>Tamb</c>). The two differ only with self-heating.</summary>
    public ChargeTemperature Temperature { get; init; }
    /// <summary>Null: the channel current has no transit time (the default).</summary>
    public ChannelTransit? Transit { get; init; }
    public ulong Seed { get; init; } = 1;
    public int Restarts { get; init; } = CurrentFitSettings.DefaultRestarts;
    public double HeldOutFraction { get; init; } = CurrentFitSettings.DefaultHeldOut;
    /// <summary>Null: no decomposition (the default).</summary>
    public DriftChargeSettings? Drift { get; init; }
    /// <summary>Capacitances typed in place of a fit (MC-18): what the step writes when the document has no S data. Null
    /// with no S data writes zero charges; set beside S data, the step refuses rather than discard the data.</summary>
    public TypedCharges? Typed { get; init; }

    public static ChargeFitSettings Default { get; } = new();

    private static readonly string[] Keys =
        ["DataSets", "Qg", "Qd", "Anchor", "FlatnessLimit", "C12Floor", "TrappedQg", "Temperature", "Transit", "Seed", "Restarts",
         "HeldOutFraction", "Drift", "Typed"];

    public static ChargeFitSettings Parse(JsonNode node, string f)
    {
        var o = Obj(node, f);
        Only(o, f, Keys);
        var s = new ChargeFitSettings
        {
            DataSets = o["DataSets"] is { } d ? CurrentFitSettings.Names(d, $"{f}.DataSets") : [],
            Qg = o["Qg"] is { } qg ? ChargeConstituentSettings.Parse(qg, $"{f}.Qg") : new(),
            Qd = o["Qd"] is { } qd ? ChargeConstituentSettings.Parse(qd, $"{f}.Qd") : new(),
            Anchor = o["Anchor"] is { } a ? CurrentFitSettings.Pair(a, $"{f}.Anchor") : null,
            FlatnessLimit = Num(o, "FlatnessLimit", $"{f}.FlatnessLimit") ?? DefaultFlatnessLimit,
            C12Floor = Num(o, "C12Floor", $"{f}.C12Floor"),
            TrappedQg = Bool(o, "TrappedQg", $"{f}.TrappedQg"),
            Temperature = CurrentConstituentSettings.Enum<ChargeTemperature>(o, "Temperature", f) ?? ChargeTemperature.Channel,
            Transit = o["Transit"] is { } trn ? ChannelTransit.Parse(trn, $"{f}.Transit") : null,
            Seed = (ulong)(Num(o, "Seed", $"{f}.Seed") ?? 1),
            Restarts = (int)(Num(o, "Restarts", $"{f}.Restarts") ?? CurrentFitSettings.DefaultRestarts),
            HeldOutFraction = Num(o, "HeldOutFraction", $"{f}.HeldOutFraction") ?? CurrentFitSettings.DefaultHeldOut,
            Drift = o["Drift"] is { } dn ? DriftChargeSettings.Parse(dn, $"{f}.Drift") : null,
            Typed = o["Typed"] is { } tn ? TypedCharges.Parse(tn, $"{f}.Typed") : null,
        };
        if (!(s.FlatnessLimit > 0)) throw new CmcFormatException($"{f}.FlatnessLimit", "it is not above 0.");
        if (s.C12Floor is { } cf && !(cf is > 0 and <= 1)) throw new CmcFormatException($"{f}.C12Floor", "it is not above 0 and at most 1.");
        if (s.Restarts < 1) throw new CmcFormatException($"{f}.Restarts", "it is below 1.");
        if (!(s.HeldOutFraction is >= 0 and < 1)) throw new CmcFormatException($"{f}.HeldOutFraction", "it is not at least 0 and below 1.");
        return s;
    }

    public JsonNode ToJson()
    {
        var o = new JsonObject();
        if (DataSets.Count > 0) o["DataSets"] = new JsonArray([.. DataSets.Select(n => (JsonNode)n)]);
        if (Qg.ToJson() is JsonObject qg && qg.Count > 0) o["Qg"] = qg;
        if (Qd.ToJson() is JsonObject qd && qd.Count > 0) o["Qd"] = qd;
        if (Anchor is { } a) o["Anchor"] = new JsonArray(a.Vgs, a.Vds);
        if (FlatnessLimit != DefaultFlatnessLimit) o["FlatnessLimit"] = FlatnessLimit;
        if (C12Floor is { } cf) o["C12Floor"] = cf;
        if (TrappedQg) o["TrappedQg"] = true;
        if (Temperature != ChargeTemperature.Channel) o["Temperature"] = Temperature.ToString();
        if (Transit is { } transit) o["Transit"] = transit.ToJson();
        if (Seed != 1) o["Seed"] = Seed;
        if (Restarts != CurrentFitSettings.DefaultRestarts) o["Restarts"] = Restarts;
        if (HeldOutFraction != CurrentFitSettings.DefaultHeldOut) o["HeldOutFraction"] = HeldOutFraction;
        if (Drift is { } d) o["Drift"] = d.ToJson();
        if (Typed is { } t) o["Typed"] = t.ToJson();
        return o;
    }
}

/// <summary>The model's <c>∂Q/∂v</c> against one measured capacitance over the training points: RMS, absolute and
/// relative to the capacitance's range (R-mc8-4).</summary>
public sealed record CapacitanceErrorRecord(double Rms, double Relative);

/// <summary>The charge step's result as the document records it (R-mc8-4).</summary>
public sealed record ChargeFitRecord
{
    /// <summary>The capacitances a report names, in matrix order: <c>C11, C12</c> are <c>Qg</c>'s, <c>C21, C22</c> <c>Qd</c>'s.</summary>
    public static readonly IReadOnlyList<string> Capacitances = ["C11", "C12", "C21", "C22"];

    /// <summary>The constituents exactly as <c>model.json</c> will carry them.</summary>
    public required Constituent Qg { get; init; }
    public required Constituent Qd { get; init; }
    /// <summary>The cache key of the constituents' arrays; empty when both are equations.</summary>
    public string Arrays { get; init; } = "";
    /// <summary>Where both charges are zero.</summary>
    public (double Vgs, double Vds) Anchor { get; init; }
    public IReadOnlyDictionary<string, CapacitanceErrorRecord> Errors { get; init; } =
        new Dictionary<string, CapacitanceErrorRecord>(StringComparer.Ordinal);
    /// <summary>A line-integral table's two-path difference — RMS of <c>Q_A − Q_B</c> over the grid as a fraction of the
    /// charge's range — per charge built that way.</summary>
    public IReadOnlyDictionary<string, double> PathDifference { get; init; } = new Dictionary<string, double>(StringComparer.Ordinal);
    /// <summary>With the drift decomposition: the RMS spread of <c>Cds</c> across <c>vgs</c> at fixed <c>vds</c>, as a fraction
    /// of <c>Cds</c>'s RMS — what <c>QDS(vds)</c> cannot represent (R-mc8-3).</summary>
    public double? CdsSpread { get; init; }
    /// <summary>The trap block <c>Qd</c> takes its trap inputs under (MC-10), as the <c>.cmodel</c> carries it; null when the
    /// charges are trap-independent.</summary>
    public ModelTraps? Traps { get; init; }
    /// <summary>The number of S points the charges were fitted to (MC-17); 0 in a record written before it was kept.</summary>
    public int Points { get; init; }
    /// <summary>The capacitances the charges were typed with (MC-18); null when they were fitted.</summary>
    public TypedCharges? Typed { get; init; }
    /// <summary>The transit time the charges were fitted beside, which the exported model carries; null for none.</summary>
    public ChannelTransit? Transit { get; init; }
    public IReadOnlyList<string> Report { get; init; } = [];

    private static readonly string[] Keys = ["Constituents", "Arrays", "Anchor", "Errors", "PathDifference", "CdsSpread", "Traps", "Points", "Typed", "Transit", "Report"];

    public static ChargeFitRecord Parse(JsonNode node, string f)
    {
        var o = Obj(node, f);
        Only(o, f, Keys);
        var c = Obj(o["Constituents"] ?? throw new CmcFormatException($"{f}.Constituents", "it is missing."), $"{f}.Constituents");
        Only(c, $"{f}.Constituents", ["Qg", "Qd"]);
        Constituent One(string name)
        {
            string g = $"{f}.Constituents.{name}";
            var n = c[name] ?? throw new CmcFormatException(g, "it is missing.");
            try { return CmodelFile.ParseConstituentJson(n.ToJsonString(), g); }
            catch (CmodelFormatException ex) { throw new CmcFormatException(ex.Field, ex.Message[(ex.Field.Length + 2)..]); }
        }
        var errors = new Dictionary<string, CapacitanceErrorRecord>(StringComparer.Ordinal);
        if (o["Errors"] is { } en)
        {
            var eo = Obj(en, $"{f}.Errors");
            Only(eo, $"{f}.Errors", [.. Capacitances]);
            foreach (var (k, v) in eo)
            {
                var (rms, rel) = CurrentFitSettings.Pair(v!, $"{f}.Errors.{k}");
                errors[k] = new CapacitanceErrorRecord(rms, rel);
            }
        }
        var paths = new Dictionary<string, double>(StringComparer.Ordinal);
        if (o["PathDifference"] is { } pn)
        {
            var po = Obj(pn, $"{f}.PathDifference");
            Only(po, $"{f}.PathDifference", ["Qg", "Qd"]);
            foreach (var (k, v) in po) paths[k] = NumberOf(v, $"{f}.PathDifference.{k}");
        }
        IReadOnlyList<string> report = o["Report"] is { } rn
            ? rn is JsonArray a ? [.. a.Select((x, i) => x is JsonValue v && v.TryGetValue<string>(out var t) ? t
                                                         : throw new CmcFormatException($"{f}.Report[{i}]", "it is not a string."))]
                                : throw new CmcFormatException($"{f}.Report", "it is not a list.")
            : [];
        return new ChargeFitRecord
        {
            Qg = One("Qg"), Qd = One("Qd"), Arrays = Str(o, "Arrays", $"{f}.Arrays", required: false) ?? "",
            Anchor = o["Anchor"] is { } an ? CurrentFitSettings.Pair(an, $"{f}.Anchor") : (0, 0),
            Errors = errors, PathDifference = paths, CdsSpread = Num(o, "CdsSpread", $"{f}.CdsSpread"),
            Traps = o["Traps"] is { } tn ? CurrentFitRecord.TrapsOf(tn, $"{f}.Traps") : null,
            Points = (int)(Num(o, "Points", $"{f}.Points") ?? 0),
            Typed = o["Typed"] is { } typedNode ? TypedCharges.Parse(typedNode, $"{f}.Typed") : null,
            Transit = o["Transit"] is { } transitNode ? ChannelTransit.Parse(transitNode, $"{f}.Transit") : null, Report = report,
        };
    }

    public JsonNode ToJson()
    {
        var o = new JsonObject
        {
            ["Constituents"] = new JsonObject
            {
                ["Qg"] = JsonNode.Parse(CmodelFile.ConstituentJson(Qg)),
                ["Qd"] = JsonNode.Parse(CmodelFile.ConstituentJson(Qd)),
            },
        };
        if (Arrays.Length > 0) o["Arrays"] = Arrays;
        o["Anchor"] = new JsonArray(Anchor.Vgs, Anchor.Vds);
        if (Errors.Count > 0)
        {
            var eo = new JsonObject();
            foreach (string k in Capacitances)
                if (Errors.TryGetValue(k, out var e)) eo[k] = new JsonArray(e.Rms, e.Relative);
            o["Errors"] = eo;
        }
        if (PathDifference.Count > 0)
        {
            var po = new JsonObject();
            foreach (string k in (string[])["Qg", "Qd"]) if (PathDifference.TryGetValue(k, out double v)) po[k] = v;
            o["PathDifference"] = po;
        }
        if (CdsSpread is { } spread) o["CdsSpread"] = spread;
        if (Traps is { } traps) o["Traps"] = JsonNode.Parse(CmodelFile.TrapsJson(traps));
        if (Points > 0) o["Points"] = Points;
        if (Typed is { } typed) o["Typed"] = typed.ToJson();
        if (Transit is { } transit) o["Transit"] = transit.ToJson();
        if (Report.Count > 0) o["Report"] = new JsonArray([.. Report.Select(l => (JsonNode)l!)]);
        return o;
    }
}
