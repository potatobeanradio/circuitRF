// Fitting the extrinsic network (brief-modelcomposer-5; overview D5, D13).
//
// Every method here is a least-squares problem over the network's free variables, with the network solved by the
// linear engine at each trial point (SixPinNetwork.Blocks) — nothing re-stamps it — and the residual vector built from
// three kinds of term:
//
//   (a) FLATNESS at the active points. Through a correct shell the intrinsic Y is a lumped, frequency-independent
//       G + jωC ([P1] §5.6.1–5.6.3), so each of Re Y_ij and Im Y_ij / ω is constant across the flatness band. The
//       residual is each one's deviation from its own band mean, divided by the point's admittance scale.
//   (b) THE COLD-FET MODELS at the cold points ([P1] §5.5.2), compared in the MEASURED domain. The cold core's own
//       elements are not coordinates: each trial de-embeds the point, fits the core in closed form, embeds that core
//       back through the trial network and compares with the measurement (variable projection).
//         · pinch-off, Vds = 0: Gm = 0, R_DS → ∞, intrinsic C_DS = 0 ([P1] §5.5.2.2), so the core is a reciprocal
//           capacitance matrix [[Cgs + Cgd, −Cgd], [−Cgd, Cgd]]. The residual is Y, per entry, ÷ ωC_scale — eq. 5.4's
//           quantities, with the series elements kept rather than neglected, which is what separates an outer
//           capacitance from an inner one at all.
//         · forward gate, Vds = 0, extreme ([P1] §5.5.2.4.1): the intrinsic device is one node, so the extrinsic Y is
//           the network's own with its intrinsic ports shorted (Y_aa); the residual is Z, ÷ Z_scale (eq. 5.7's domain).
//         · forward gate, moderate ([P1] Fig. 5.17): Z_int = [[Z1 + Rch/3, Rch/2], [Rch/2, Rch]],
//           Z1 = R1 ∥ C1. R_ch is given (a test structure's); 1/Z1 = 1/R1 + jωC1 is linear in its two unknowns.
//   (c) optionally, S against a fitted small-signal circuit at each active point: the band-mean G + jωC, embedded.
//
// The weights make each term's cost its weight times its mean square. A mutual's |k| < 1 is a residual that is zero
// inside. The variables are coordinates of the unit box — logarithmic for a positive quantity — so the registry's
// ask/tell algorithms drive this cost unchanged (src/Engine/Optimization); they never call a simulator.
//
// COLD-FET DIRECT alternates two Levenberg–Marquardt fits until neither moves: the capacitances on the pinch-off
// residual with the series elements held, then the resistances, inductances and mutuals on the forward residual with
// the capacitances held. MULTI-BIAS runs a seeded global search per start, polishes each with Levenberg–Marquardt and
// keeps the best; the spread of the polished starts is reported beside each standard error. The coordinates, the
// searches and the identifiability report are BoxLeastSquares', which the passive fit (MC-12) shares.
//
// Nothing here writes: Run returns a result, Apply puts it in a document, FitFile does both and saves. A cancelled run
// throws OperationCanceledException and the document — and the file — keep the previous values (D13).

using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using CircuitRF.Engine;
using CircuitRF.Engine.Modeling;

namespace CircuitRF.Design.Modeling;

/// <summary>One fitted variable and how well the data determines it (R-mc5-4).</summary>
public sealed record FittedVariable(
    string Name, double Value, double Min, double Max,
    /// <summary>Standard error, base SI; +∞ when the data does not move the residual at all.</summary>
    double StdError,
    double RelativeError,
    /// <summary>max − min of this variable over the polished starts; 0 for a single start.</summary>
    double Spread,
    /// <summary><c>Min</c> or <c>Max</c> when the optimum sits on that bound.</summary>
    string? AtBound,
    /// <summary>The variable this one is most correlated with, and the correlation.</summary>
    string? Partner, double Correlation,
    bool Poor);

/// <summary>The identifiability report: every fitted variable, and the one-line findings.</summary>
public sealed record IdentifiabilityReport(IReadOnlyList<FittedVariable> Variables, IReadOnlyList<string> Lines)
{
    public FittedVariable this[string name] => Variables.Single(v => v.Name == name);
}

/// <summary>What a fit found. <see cref="Values"/> holds every network variable — fitted, tied and locked — in base SI.</summary>
public sealed record NetworkFitResult(
    IReadOnlyDictionary<string, double> Values,
    IdentifiabilityReport Report,
    NetworkFitSettings Settings,
    NetworkFitMethod Method,
    double Cost,
    IReadOnlyList<string> Notes,
    long Evaluations)
{
    /// <summary>A fit over several sizes (MC-FAM R-mcfam-3): every variable's periphery rule after the fit, which Apply writes
    /// as its <c>Scaling</c>; null for a one-size fit, which leaves the rules alone.</summary>
    public IReadOnlyDictionary<string, string>? Rules { get; init; }
    /// <summary>What the fit over several sizes found, one line each: the sizes, each rule chosen and how far the next one
    /// lay, each size alone against in the family, and which start won.</summary>
    public IReadOnlyList<string> FamilyLines { get; init; } = [];
    /// <summary>A fit over several sizes: the shared cold cores at the base (<c>Cgs</c>, <c>Cgd</c>, <c>Cds</c>, <c>G1</c>,
    /// <c>C1</c>), each size's being these times its periphery ratio; null otherwise. Reported, never written.</summary>
    public IReadOnlyDictionary<string, double>? Core { get; init; }
}

public static class NetworkFit
{
    /// <summary>
    /// Whether the channel conducts as a resistor at a bias whose common-source Y21 and Y22 (at the lowest frequency) are
    /// these: an output mostly conductance, and gds above gm — as at Vds near 0 with the channel on. No lumped capacitance is
    /// measured there: the channel under the gate is a distributed RC line, and a few pH of series inductance moves Cds by
    /// ΔL·gds², hundreds of fF. Asking the network for a positive Cds there drove a fit's Ls to its 500 pH bound.
    /// </summary>
    public static bool ConductsAsResistor(Complex y21, Complex y22) =>
        y22.Real >= 0.5 * y22.Magnitude && y22.Real > Math.Abs(y21.Real);

    /// <summary>A point is at Vds = 0 V within this, volts.</summary>
    public const double ZeroVds = 0.02;

    /// <summary>
    /// Fits the network of <paramref name="doc"/> to <paramref name="data"/> (the open document's normalised data) with
    /// the document's settings. Throws <see cref="ModelingException"/> for a refusal and
    /// <see cref="OperationCanceledException"/> when cancelled; nothing is written either way.
    /// </summary>
    public static NetworkFitResult Run(string cmcPath, CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data,
                                       RunControl? rc = null)
    {
        // MC-FAM R-mcfam-3: a document over several sizes fits one base network and one rule per variable to them all.
        if (DeviceSizes.IsFamily(doc, data)) return NetworkFamilyFit.Run(Path.GetFullPath(cmcPath), doc, data, rc);
        var problem = NetworkFitProblem.Build(Path.GetFullPath(cmcPath), doc, data);
        return problem.Fit(rc);
    }

    /// <summary>
    /// The document with <paramref name="result"/> in its Network block (R-mc5-5): each fitted and tied variable's
    /// <c>Value</c>, the resolved settings (the chosen points included, so they can be edited), and the record. The
    /// changed values change the intrinsic cache's key, and <see cref="StaleSteps"/> names the steps computed before.
    /// </summary>
    public static CmcDocument Apply(CmcDocument doc, NetworkFitResult result)
    {
        var n = CmcExtrinsic.Network(doc);
        var vars = new Dictionary<string, NetworkVariableSettings>(n.Variables, StringComparer.Ordinal);
        foreach (var (name, value) in result.Values)
        {
            var s = vars.GetValueOrDefault(name) ?? new NetworkVariableSettings();
            if (s.Lock && s.Tie is null) continue;       // a locked value is never fitted, so never rewritten
            vars[name] = s with { Value = value };
        }
        // MC-FAM: the rules a fit over several sizes chose are the network's from now on, as model scale writes them.
        if (result.Rules is { } rules)
            foreach (var (name, rule) in rules)
            {
                var s = vars.GetValueOrDefault(name) ?? new NetworkVariableSettings();
                if ((s.Scaling ?? CircuitRF.Core.Devices.Composed.PeripheryScaling.Fixed) != rule) vars[name] = s with { Scaling = rule };
            }
        var updated = n with { Variables = vars, Fit = result.Settings };
        var record = new NetworkFitRecord
        {
            Method = result.Method.ToString(),
            Cost = result.Cost,
            Digest = Digest(updated),
            Variables = result.Report.Variables.ToDictionary(
                v => v.Name, v => new FittedValueRecord(v.StdError, v.Spread, v.AtBound), StringComparer.Ordinal),
            Report = [.. result.Report.Lines, .. result.FamilyLines],
        };
        return CmcExtrinsic.With(doc, updated with { Result = record });
    }

    /// <summary>
    /// Reads the <c>.cmc</c>, fits, applies and writes it back — the operation the window and the <c>model</c> verb both
    /// call. <paramref name="data"/> null opens the document's data through its cache. Cancelled, nothing is written.
    /// </summary>
    public static NetworkFitResult FitFile(string cmcPath, IReadOnlyDictionary<string, NormalisedData>? data = null,
                                           RunControl? rc = null)
    {
        var doc = CmcFile.Read(cmcPath);
        data ??= new CmcCache(cmcPath).Open(doc, rc).Data;
        var result = Run(cmcPath, doc, data, rc);
        rc?.ThrowIfCancellationRequested();
        CmcFile.Write(cmcPath, CmcStamps.StampNetwork(Apply(doc, result), CmcStamps.DataDigest(cmcPath, doc), cmcPath));
        return result;
    }

    /// <summary>
    /// The digest of a network block's schematic and the values its variables take — what a later step records, so a
    /// changed network makes it stale.
    /// </summary>
    public static string Digest(NetworkSettings n)
    {
        var sb = new StringBuilder(n.Schematic ?? "").Append('\n');
        foreach (var (k, v) in n.Values.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            sb.Append(k).Append('=').Append(v.ToString("R", CultureInfo.InvariantCulture)).Append('\n');
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }

    /// <summary>
    /// The digest with the network's laws in it, which the settings alone do not hold: an edited law gives every other size
    /// another network whatever it gives the base. A network without laws digests as <see cref="Digest(NetworkSettings)"/> does.
    /// </summary>
    public static string Digest(string cmcPath, CmcDocument doc)
    {
        string values = Digest(CmcExtrinsic.Network(doc)), laws = SizingKey(cmcPath, doc);
        return laws.Length == 0 ? values : Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(values + "\n" + laws)))[..16];
    }

    /// <summary><see cref="PinNetwork.SizingKey"/> of the document's network; empty when it has no law or cannot be read (which
    /// whatever reads it next says). A network whose cell declares no size parameter is not read at all.</summary>
    internal static string SizingKey(string cmcPath, CmcDocument doc)
    {
        if (CmcExtrinsic.Network(doc).Schematic is not { } schematic) return "";
        string dir = Path.GetDirectoryName(Path.GetFullPath(cmcPath))!, path = DataImport.ResolveSource(dir, schematic);
        try { return File.Exists(path) && NetworkCell.Declared(path).Count > 0 ? SixPinNetwork.Load(path, DeviceSizes.Base(doc)).SizingKey : ""; }
        catch (Exception ex) when (ex is IOException or ModelingException or UnauthorizedAccessException) { return ""; }
    }

    /// <summary>
    /// The steps whose result was computed through a different network (R-mc5-5): an entry of the document's
    /// <c>Steps</c> object that records a <c>Network</c> digest other than the current one.
    /// </summary>
    public static IReadOnlyList<string> StaleSteps(CmcDocument doc, string? cmcPath = null)
    {
        if (doc.Steps is not JsonObject steps) return [];
        string now = cmcPath is null ? Digest(CmcExtrinsic.Network(doc)) : Digest(cmcPath, doc);
        var stale = new List<string>();
        foreach (var (name, node) in steps)
            if (node is JsonObject o && o["Network"] is JsonValue v && v.TryGetValue<string>(out var d) && d != now)
                stale.Add(name);
        return stale;
    }
}

/// <summary>One bias point a fit reads: its S at the device plane and the admittance it implies, per frequency.</summary>
internal sealed class FitPoint
{
    public required PointRef Ref { get; init; }
    public required BiasPoint Bias { get; init; }
    public required double[] F { get; init; }
    public required string AxisKey { get; init; }
    public required C2[] S { get; init; }
    public required C2[] Y { get; init; }
    public required double Z0 { get; init; }
    /// <summary>Measured other than common source, so <see cref="Y"/> is converted: its gate entries are the measurement's
    /// noise when the gate sat behind a large bias resistor.</summary>
    public bool Converted { get; init; }
    /// <summary>The configuration it was measured in, and its Y as measured (pads off): what a fit over several sizes compares
    /// a converted point with (MC-FAM), the model converted, never the data.</summary>
    public MeasuredConfiguration As { get; init; } = MeasuredConfiguration.CommonSource;
    public C2[] YAsMeasured { get; init; } = [];
}

[Flags]
internal enum FitTerms { None = 0, Flatness = 1, PinchOff = 2, Forward = 4, SmallSignal = 8, Physical = 16, Cold = PinchOff | Forward }

/// <summary>The points of one device size a network fit reads (MC-FAM): its cold and active points, and each variable's
/// factor from the base network to this size under the rules in force. A one-size fit has one group, at the base.</summary>
internal sealed class SizeGroup
{
    public required DeviceSize? Size { get; init; }
    /// <summary>The base size itself: its network is the base values, unscaled.</summary>
    public required bool IsBase { get; init; }
    public required FitPoint[] Active { get; init; }
    public FitPoint? Pinch { get; init; }
    public FitPoint? Forward { get; init; }
    /// <summary>Every measured bias of this size but those where the channel conducts as a resistor, where the physical term
    /// asks for no negative intrinsic capacitance.</summary>
    public FitPoint[] Every { get; init; } = [];
    /// <summary>The physical term's capacitance scale: the median of <see cref="Every"/>'s measured capacitance scales.</summary>
    public double EveryScale { get; init; } = 1e-15;
    /// <summary>The points of <see cref="Every"/> in saturation — measured low-frequency Re Y21 at least
    /// <see cref="NetworkFitProblem.DrivenGm"/> of the size's largest, and Re Y22 at most
    /// <see cref="NetworkFitProblem.SaturatedGds"/> of their own Re Y21: where −Cm/Gm is a transit delay. Near pinch-off Gm is
    /// too small for its phase to mean anything, and at the knee Cm is the channel's charge moving between source and drain.</summary>
    public FitPoint[] Driven { get; init; } = [];
    /// <summary>Per variable (network order), the factor its rule gives at this size; empty for the base.</summary>
    public double[] Factors { get; set; } = [];
}

internal sealed class NetworkFitProblem
{
    private readonly SixPinNetwork _network;
    private readonly FitVariables _v;
    private readonly NetworkFitSettings _settings;
    private readonly SizeGroup[] _groups;
    private readonly DeviceSize? _base;
    private readonly string[] _rules;
    private readonly (double Lo, double Hi) _flatBand;
    private readonly (double Lo, double Hi)? _coldBand;
    private readonly List<string> _notes;
    private readonly EvaluationCounter _counter = new();
    /// <summary>A family's shared cold core as coordinates after the network's (MC-FAM): C_gs, C_gd (and C_ds with
    /// PinchOffCds) of the pinched-off core and, for the moderate forward variant, its G1 and C1 — the base device's, each size
    /// taking them times its periphery ratio. Empty for a one-size fit, whose cores are each point's own closed form.</summary>
    private readonly FitCoordinate[] _core;
    /// <summary>The network's free coordinates, then the core's.</summary>
    private readonly FitCoordinate[] _coords;

    /// <summary>Every coordinate the searches move: the network's free variables, then a family's core.</summary>
    internal FitCoordinate[] Coordinates => _coords;

    private NetworkFitProblem(SixPinNetwork network, FitVariables v, NetworkFitSettings settings, SizeGroup[] groups, DeviceSize? baseSize,
                              string[] rules, (double, double) flatBand, List<string> notes)
    {
        _network = network;
        _v = v;
        _settings = settings;
        _groups = groups;
        _base = baseSize;
        _rules = rules;
        // A tie holds at every size: the tied value takes its target's rule (MC-FAM), whatever its own says.
        for (int i = 0; i < _rules.Length; i++)
            if (v.TieOf(i) is >= 0 and var t) _rules[i] = _rules[t];
        _flatBand = flatBand;
        _coldBand = settings.ColdBand;
        _notes = notes;
        foreach (var g in _groups) Refactor(g);
        _core = baseSize is null ? [] : CoreCoordinates(v.Free.Length, settings, MeasuredCapacitance());
        _coords = _core.Length == 0 ? v.Free : [.. v.Free, .. _core];
    }

    /// <summary>A family's measured capacitance scale at the base: each pinched-off point's largest |Im Y|/ω at its lowest
    /// cold-band frequency, as measured, divided by its periphery ratio — the geometric mean over sizes.</summary>
    private double MeasuredCapacitance()
    {
        var each = new List<double>();
        foreach (var g in _groups)
        {
            if (g.Pinch is not { } p || _base is null || g.Size is null) continue;
            int k = BandIndices(p, _coldBand)[0];
            var y = (p.Converted ? p.YAsMeasured : p.Y)[k];
            double c = new[] { y.A, y.B, y.C, y.D }.Max(x => Math.Abs(x.Imaginary)) / W(p.F[k]) / DeviceSizes.Ratio(g.Size, _base);
            if (c > 0 && double.IsFinite(c)) each.Add(c);
        }
        return each.Count == 0 ? 1e-13 : Math.Exp(each.Average(Math.Log));
    }

    /// <summary>The forward-gate point the cold term reads, named or chosen (the first size's, in a family).</summary>
    public PointRef? ForwardPoint => _groups[0].Forward?.Ref;

    internal FitVariables Variables => _v;
    internal NetworkFitSettings Settings => _settings;
    internal IReadOnlyList<SizeGroup> Groups => _groups;
    internal DeviceSize? BaseSize => _base;
    internal SixPinNetwork Network => _network;
    internal List<string> Notes => _notes;
    internal long Evaluations => _counter.Count;

    /// <summary>The core's coordinates, each capacitance bounded to a thousandth of the measured scale <paramref name="c"/>
    /// below and ten times it above: a core capacitance far above everything the terminals show is a degenerate valley — a
    /// junction shorting its terminals at every frequency — that a common-gate measurement cannot see out of.</summary>
    private static FitCoordinate[] CoreCoordinates(int at, NetworkFitSettings settings, double c)
    {
        double lo = c / 1e3, hi = c * 10;
        var list = new List<FitCoordinate>
        {
            new(at, CoreCgs, NetworkElementKind.Capacitance, lo, hi, true),
            new(at + 1, CoreCgd, NetworkElementKind.Capacitance, lo, hi, true),
        };
        if (settings.PinchOffCds) list.Add(new(at + list.Count, CoreCds, NetworkElementKind.Capacitance, lo, hi, true));
        if (settings.ForwardVariant == ForwardVariant.Moderate)
        {
            list.Add(new(at + list.Count, CoreG1, NetworkElementKind.Other, 1e-9, 1e3, true));
            list.Add(new(at + list.Count, CoreC1, NetworkElementKind.Capacitance, lo, hi * 100, true));
        }
        return [.. list];
    }

    /// <summary>The shared cold core's coordinate names, as the report lists them.</summary>
    internal const string CoreCgs = "core Cgs", CoreCgd = "core Cgd", CoreCds = "core Cds", CoreG1 = "core G1", CoreC1 = "core C1";

    private double[] Net(double[] coords) => _core.Length == 0 ? coords : coords[.._v.Free.Length];

    private double[] Core(double[] coords) => _core.Length == 0 ? [] : coords[_v.Free.Length..];

    /// <summary>The core coordinates' start at a network (free values): its pinched-off point's drain capacitance — the one
    /// entry a common-gate measurement determines — shared out, and the moderate core's closed form.</summary>
    private double[] CoreStart(double[] networkFree) => _core.Length == 0 ? [] : CoreStartAll(_v.Compose(networkFree));

    private double[] CoreStartAll(double[] all)
    {
        var states = _groups.Select(g => Prepare(all, g)).ToArray();
        double c22 = 1e-14;
        try { if (SharedPinchCore(states) is { } cm && cm[3] > 0) c22 = cm[3]; }
        catch (Exception ex) when (BoxLeastSquares.Failure(ex)) { }
        var start = new List<double> { c22 / 2, c22 / 2 };
        if (_settings.PinchOffCds) start.Add(c22 / 2);
        if (_settings.ForwardVariant == ForwardVariant.Moderate) { start.Add(1); start.Add(1e-13); }
        return [.. start.Select((x, j) => _core[j].Decode(_core[j].Encode(x)))];
    }

    /// <summary>The core's values at <paramref name="coords"/>, named, for the report.</summary>
    internal IReadOnlyList<(string Name, double Value)> CoreValues(double[] coords) =>
        [.. _core.Select((c, j) => (c.Name, Core(coords)[j]))];

    /// <summary>Each variable's rule now (network order).</summary>
    internal string Rule(int variable) => _rules[variable];

    /// <summary>Sets a variable's rule and the factors every size takes from it.</summary>
    internal void SetRule(int variable, string rule)
    {
        if (_v.TieOf(variable) >= 0) return;    // a tied value's rule is its target's, set with it
        for (int i = 0; i < _rules.Length; i++)
        {
            if (i != variable && _v.TieOf(i) != variable) continue;
            if (_network.Sizing.IsCoefficient(_v.Vars[i].Name)) continue;   // its law is its scaling
            _rules[i] = rule;
            foreach (var g in _groups)
                if (!g.IsBase) g.Factors[i] = DeviceSizes.Factor(rule, g.Size!, _base!);
        }
    }

    private void Refactor(SizeGroup g) =>
        g.Factors = g.IsBase ? [] : [.. _rules.Select(r => DeviceSizes.Factor(r, g.Size!, _base!))];

    // ── Building the problem ──────────────────────────────────────────────────

    public static NetworkFitProblem Build(string cmcPath, CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data) =>
        Build(cmcPath, doc, data, family: false, only: null);

    /// <summary>
    /// The problem over <paramref name="doc"/>'s data. With <paramref name="family"/>, one group per training size (the
    /// held-out size left out), each embedded in the network scaled from the base; with <paramref name="only"/>, that one size
    /// alone, fitted as its own base (a per-size fit, MC-FAM R-mcfam-4). Otherwise every point, as one device.
    /// </summary>
    internal static NetworkFitProblem Build(string cmcPath, CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data,
                                            bool family, DeviceSize? only, IReadOnlyDictionary<string, double>? starts = null)
    {
        string dir = Path.GetDirectoryName(cmcPath)!;
        var net = CmcExtrinsic.Network(doc);
        if (net.Schematic is null)
            throw new ModelingException("Network", "there is no extrinsic network to fit; choose one first.");
        var network = SixPinNetwork.Of(dir, doc)!;
        var settings = net.Fit ?? NetworkFitSettings.Default;
        var notes = new List<string>();

        // Variables: start, bounds, ties, locks (R-mc5-1.3, R-mc5-2).
        var fv = FitVariables.Build(network.Variables, net.Variables, v => SixPinNetwork.DefaultFor(v), "Network.Variables", notes, starts);
        if (only is not null && network.SizeParameters.Count > 0)
        {
            var held = CoefficientCheck.HeldInProportion(network, fv, net.Variables, only);
            if (held != net.Variables) fv = FitVariables.Build(network.Variables, held, v => SixPinNetwork.DefaultFor(v), "Network.Variables", [], starts);
        }
        if (fv.Free.Length == 0) throw new ModelingException("Network", "every variable is locked or tied; there is nothing to fit.");

        // The data at the device plane, each point with its size.
        var baseSize = DeviceSizes.Base(doc);
        var heldOut = family || only is not null ? DeviceSizes.HeldOut(doc, data) : null;
        var pads = PadDeembedding.Load(CmcExtrinsic.Pads(doc), dir);
        var points = new List<(FitPoint Point, DeviceSize? Size)>();
        foreach (var set in doc.DataSets)
        {
            if (!data.TryGetValue(set.Name, out var nd) || nd.S is null || nd.Ports != 2) continue;
            var plane = set.Conditions.ReferencePlane ?? ReferencePlane.Probe;
            if (plane == ReferencePlane.Intrinsic) continue;
            if (only is not null && !nd.Points.Any(bp => DeviceSizes.Of(doc, set, bp) is { } z && z.Same(only))) continue;
            var d = plane is ReferencePlane.Instrument or ReferencePlane.Probe ? pads.Remove(nd, set.Name) : nd;
            double[] f = d.FrequenciesHz!;
            string axis = string.Join(",", f.Select(x => x.ToString("R", CultureInfo.InvariantCulture)));
            // brief-mc-cg R-mccg-5: as the extraction does, a set measured common gate is converted to common source once its
            // pads are off, so the network is fitted to one device whichever way each set was measured.
            var measuredAs = set.Conditions.MeasuredAs;
            if (measuredAs == MeasuredConfiguration.CommonDrain) throw new ModelingException(set.Name, TerminalConfiguration.CommonDrainRefusal);
            for (int p = 0; p < d.Count; p++)
            {
                var bp = d.Points[p];
                var size = family || only is not null ? DeviceSizes.Of(doc, set, bp) : null;
                if (only is not null && !size!.Same(only)) continue;
                if (family && heldOut is not null && size!.Same(heldOut)) continue;
                var s = new C2[f.Length];
                var y = new C2[f.Length];
                var ym = new C2[f.Length];
                for (int k = 0; k < f.Length; k++)
                {
                    s[k] = new C2(d.SAt(p, k, 0, 0), d.SAt(p, k, 0, 1), d.SAt(p, k, 1, 0), d.SAt(p, k, 1, 1));
                    y[k] = NetworkAlgebra.SToY(s[k], d.Z0);
                    ym[k] = y[k];
                    if (measuredAs != MeasuredConfiguration.CommonSource)
                    {
                        y[k] = TerminalConfiguration.Convert(y[k], measuredAs, MeasuredConfiguration.CommonSource);
                        s[k] = NetworkAlgebra.YToS(y[k], d.Z0);
                    }
                }
                points.Add((new FitPoint
                {
                    Ref = new PointRef(set.Name, bp.PointId), Bias = bp, F = f, AxisKey = axis, S = s, Y = y, Z0 = d.Z0,
                    Converted = measuredAs != MeasuredConfiguration.CommonSource, As = measuredAs, YAsMeasured = ym,
                }, size));
            }
        }
        if (points.Count == 0) throw new ModelingException("Network", "no data set holds S at the device plane or before it; there is nothing to fit to.");

        // One group per size in a family; one group of every point otherwise.
        var bySize = new List<(DeviceSize? Size, List<FitPoint> Points)>();
        foreach (var (pt, size) in points)
        {
            int g = family ? bySize.FindIndex(x => x.Size!.Same(size!)) : (bySize.Count == 0 ? -1 : 0);
            if (g < 0) bySize.Add((size, [pt]));
            else bySize[g].Points.Add(pt);
        }
        if (family)
            bySize = [.. bySize.OrderBy(x => x.Size!.Same(baseSize!) ? 0 : 1).ThenBy(x => x.Size!.Periphery).ThenBy(x => x.Size!.Fingers)];

        // Which points (R-mc5-1), per size.
        bool cold = settings.Method != NetworkFitMethod.MultiBias || settings.Weights.Cold > 0;
        bool needCold = settings.Method != NetworkFitMethod.MultiBias;
        var groups = new List<SizeGroup>();
        foreach (var (size, list) in bySize)
        {
            string who = family ? $"The {size} size: " : "";
            // A named point belongs to one size; another size chooses its own.
            bool sized = family || only is not null;
            PointRef? Named(PointRef? r) => r is not null && (!sized || list.Any(p => p.Ref == r)) ? r : null;
            // A cold point the fit does not use is not looked for: a named one (an earlier fit's choice) whose data set has
            // gone is no refusal when its term is weighted out.
            var pinch = cold ? Choose(list, Named(settings.PinchOff), IsPinchedOff, lowest: true) : null;
            var forward = cold ? Choose(list, Named(settings.Forward), IsForward, lowest: false) : null;
            if (needCold && pinch is null)
                throw new ModelingException("Cold-FET", who + "it needs a pinch-off point: S at Vds = 0 V with Vgs below threshold; none of the data is one.");
            if (needCold && forward is null)
                throw new ModelingException("Cold-FET", who + "it needs a forward-gate point: S at Vds = 0 V with the gate forward-biased; none of the data is one.");
            if (cold && !needCold && (pinch is null || forward is null))
                notes.Add(who + (pinch is null && forward is null
                    ? "No pinch-off or forward-gate point at Vds = 0 V; the cold term is left out."
                    : $"No {(pinch is null ? "pinch-off" : "forward-gate")} point at Vds = 0 V; the cold term uses what there is."));
            if (forward is not null && settings.ForwardVariant == ForwardVariant.Moderate && settings.ChannelResistance is null)
                throw new ModelingException("Network.Fit.ChannelResistance", "the moderate forward variant needs the channel resistance, from another test structure.");

            var named = sized ? settings.Active.Where(r => list.Any(p => p.Ref == r)).ToList() : settings.Active;
            var active = settings.Method == NetworkFitMethod.ColdFet ? [] : ChooseActive(list, named);
            if (settings.Method != NetworkFitMethod.ColdFet && active.Length == 0)
                throw new ModelingException("Multi-bias", who + "it needs S at an active bias point (Vds above 0 V); none of the data is one.");
            if (settings.Method == NetworkFitMethod.MultiBias && settings.Weights is { Flatness: 0, SmallSignal: 0 } && pinch is null && forward is null)
                throw new ModelingException("Network.Fit.Weights", who + "only the cold term is weighted, and the data holds no cold point; the cost would measure nothing.");
            var every = list.Where(p => !p.Bias.Excluded && !NetworkFit.ConductsAsResistor(p.Y[0].C, p.Y[0].D)).ToArray();
            double topGm = every.Length == 0 ? 0 : every.Max(p => p.Y[0].C.Real);
            var driven = topGm > 0
                ? every.Where(p => p.Y[0].C.Real >= DrivenGm * topGm && p.Y[0].D.Real <= SaturatedGds * p.Y[0].C.Real).ToArray()
                : [];
            groups.Add(new SizeGroup
            {
                Size = size, IsBase = !family || size!.Same(baseSize!), Active = active, Pinch = pinch, Forward = forward,
                Every = every, Driven = driven,
                EveryScale = every.Length == 0 ? 1e-15 : every.Select(p => CapScale(p, 0)).Order().ElementAt(every.Length / 2),
            });
        }

        if (only is null) CoefficientCheck.Refuse(network, fv, [.. groups.Select(g => g.Size)]);

        var first = groups[0];
        var resolved = settings with
        {
            PinchOff = first.Pinch?.Ref ?? settings.PinchOff,
            Forward = first.Forward?.Ref ?? settings.Forward,
            Active = settings.Method == NetworkFitMethod.ColdFet ? settings.Active : [.. groups.SelectMany(g => g.Active).Select(p => p.Ref)],
        };
        var axisF = (first.Active.FirstOrDefault() ?? first.Pinch ?? first.Forward ?? points[0].Point).F;
        var band = net.FlatnessBand ?? IntrinsicQuantities.DefaultBand(axisF);
        var rules = DeviceSizes.Rules(net);
        return new NetworkFitProblem(network, fv, resolved, [.. groups], family ? baseSize : null,
                                     [.. network.Variables.Select(v => rules(v.Name))], band, notes);
    }

    private static bool AtZeroVds(FitPoint p) => Math.Abs(p.Bias.Vds) <= NetworkFit.ZeroVds && !p.Bias.Excluded;

    /// <summary>Pinched off: at the lowest frequency the output admittance is capacitive, not resistive.</summary>
    private static bool IsPinchedOff(FitPoint p) =>
        AtZeroVds(p) && p.Y[0].D.Real < 0.5 * p.Y[0].D.Magnitude;

    /// <summary>Forward gate: at the lowest frequency the input admittance is resistive, and the gate current (when
    /// measured) flows in. A converted point's input admittance is not read: measured common gate behind a large gate-bias
    /// resistor it is noise, and the forward points were refused at random by size. The stated gate current flowing in
    /// says it instead.</summary>
    private static bool IsForward(FitPoint p) =>
        AtZeroVds(p) && (p.Converted ? p.Bias.Ig > 0 : p.Y[0].A.Real > 0.5 * p.Y[0].A.Magnitude && !(p.Bias.Ig <= 0));

    private static FitPoint? Choose(IReadOnlyList<FitPoint> points, PointRef? named, Func<FitPoint, bool> test, bool lowest)
    {
        if (named is not null)
            return Find(points, named);
        var c = points.Where(test);
        return lowest ? c.MinBy(p => p.Bias.Vgs) : c.MaxBy(p => p.Bias.Vgs);
    }

    private static FitPoint Find(IReadOnlyList<FitPoint> points, PointRef r) =>
        points.FirstOrDefault(p => p.Ref == r)
        ?? throw new ModelingException(r.ToString(), "no data set holds this point with S at the device plane or before it.");

    /// <summary>
    /// The active points (R-mc5-1.2): the named ones, or one off (lowest Vgs at the highest Vds), one on (highest Vgs
    /// at the lowest Vds), one near the knee (highest Vgs, the first Vds whose Id reaches 90 % of the saturated one;
    /// without currents the Vds nearest a quarter of the highest) and one in saturation (highest Vgs and Vds).
    /// </summary>
    private static FitPoint[] ChooseActive(IReadOnlyList<FitPoint> points, IReadOnlyList<PointRef> named)
    {
        if (named.Count > 0) return [.. named.Select(r => Find(points, r))];
        var act = points.Where(p => !p.Bias.Excluded && Math.Abs(p.Bias.Vds) > NetworkFit.ZeroVds).ToList();
        if (act.Count == 0) return [];
        const double tol = 1e-6;
        double minVgs = act.Min(p => p.Bias.Vgs), maxVgs = act.Max(p => p.Bias.Vgs), maxVds = act.Max(p => p.Bias.Vds);
        var off = act.Where(p => p.Bias.Vgs <= minVgs + tol).MaxBy(p => p.Bias.Vds)!;
        var top = act.Where(p => p.Bias.Vgs >= maxVgs - tol).OrderBy(p => p.Bias.Vds).ToList();
        var on = top[0];
        var sat = top[^1];
        FitPoint knee;
        if (top.All(p => double.IsFinite(p.Bias.Id)) && sat.Bias.Id != 0)
            knee = top.First(p => Math.Abs(p.Bias.Id) >= 0.9 * Math.Abs(sat.Bias.Id));
        else
            knee = top.MinBy(p => Math.Abs(p.Bias.Vds - 0.25 * maxVds))!;
        return [.. new[] { off, on, knee, sat }.Distinct()];
    }

    // ── The residual vector ───────────────────────────────────────────────────

    private int[] BandIndices(FitPoint p, (double Lo, double Hi)? band)
    {
        var idx = Enumerable.Range(0, p.F.Length).Where(k => band is not { } b || (p.F[k] >= b.Lo && p.F[k] <= b.Hi)).ToArray();
        if (idx.Length < 2)
            throw new ModelingException(p.Ref.ToString(), $"fewer than two of its frequencies lie in the band {G((band ?? default).Lo)} to {G((band ?? default).Hi)} Hz.");
        return idx;
    }

    /// <summary>The weighted residual vector at <paramref name="all"/> (every variable's value, at the base). In a family each
    /// size's terms come in turn, through the network at that size, each size weighted equally (MC-FAM R-mcfam-3), and the
    /// cold cores are <paramref name="core"/>: the base core, times each size's periphery ratio.</summary>
    internal double[] Residuals(double[] all, double[] core, FitTerms terms)
    {
        var r = new List<double>();
        double share = 1.0 / _groups.Length;
        var states = new GroupState[_groups.Length];
        for (int i = 0; i < _groups.Length; i++) states[i] = Prepare(all, _groups[i]);
        for (int i = 0; i < _groups.Length; i++) GroupResiduals(_groups[i], states[i], terms, share, core, r);
        // A non-finite residual makes the trial point a failed evaluation (Evaluate catches it); it reaches no one.
        foreach (double x in r)
            if (!double.IsFinite(x)) throw new ArithmeticException();
        return [.. r];
    }

    private static double[] Scale(double[] all, SizeGroup g)
    {
        var v = new double[all.Length];
        for (int i = 0; i < v.Length; i++) v[i] = all[i] * g.Factors[i];
        return v;
    }

    /// <summary>One size's network at a trial point: its values (couplings held below one), the coupling penalties, and its
    /// blocks per frequency axis, solved once.</summary>
    private sealed class GroupState(SixPinNetwork network, Dictionary<string, double> values, List<double> penalties)
    {
        private readonly Dictionary<string, NetworkBlocks[]> _blocks = new(StringComparer.Ordinal);
        public List<double> Penalties { get; } = penalties;

        public NetworkBlocks[] B(FitPoint p)
        {
            if (!_blocks.TryGetValue(p.AxisKey, out var b)) _blocks[p.AxisKey] = b = network.Blocks(p.F, values);
            return b;
        }
    }

    private GroupState Prepare(double[] all, SizeGroup g)
    {
        var values = _v.Named(g.IsBase ? all : Scale(all, g));
        // A network with laws: this size's N and W, and the laws over them. A size fitted alone is still its own N and W.
        if (_network.SizeParameters.Count > 0) values = (Dictionary<string, double>)_network.Complete(values, g.Size);
        // |k| < 1 for every mutual (R-mc5-2): the network is solved with each coupling held to MaxCoupling — the
        // engine is never handed a non-physical one — and the excess is a penalty that is zero inside.
        var penalties = new List<double>();
        var k = _network.CouplingFactors(values);
        for (int i = 0; i < k.Count; i++)
        {
            penalties.Add(10 * Math.Max(0, k[i] - MaxCoupling));
            if (k[i] > MaxCoupling && values.ContainsKey(_network.Mutuals[i].M.Trim()))
                values[_network.Mutuals[i].M.Trim()] *= MaxCoupling / k[i];
        }
        return new GroupState(_network, values, penalties);
    }

    private double Ratio(SizeGroup g) => _base is null || g.IsBase ? 1 : DeviceSizes.Ratio(g.Size!, _base);

    /// <summary>The base pinch-off core's band-mean capacitance matrix: each size's de-embedded one divided by its ratio,
    /// averaged over the sizes.</summary>
    private double[]? SharedPinchCore(GroupState[] states)
    {
        double[]? sum = null;
        int n = 0;
        for (int i = 0; i < _groups.Length; i++)
        {
            var g = _groups[i];
            if (g.Pinch is null) continue;
            var (_, _, _, cm) = Lumped(g.Pinch, states[i].B(g.Pinch), BandIndices(g.Pinch, _coldBand));
            sum ??= new double[4];
            double k = Ratio(g);
            for (int e = 0; e < 4; e++) sum[e] += cm[e] / k;
            n++;
        }
        if (sum is null) return null;
        for (int e = 0; e < 4; e++) sum[e] /= n;
        return sum;
    }

    private void GroupResiduals(SizeGroup g, GroupState st, FitTerms terms, double share, double[] core, List<double> r)
    {
        var w = _settings.Weights;
        var active = g.Active;
        if ((terms & FitTerms.Flatness) != 0 && active.Length > 0)
        {
            var piece = new List<double>();
            foreach (var p in active) Flatness(p, st.B(p), piece);
            Append(r, piece, w.Flatness * share);
        }
        int coldParts = ((terms & FitTerms.PinchOff) != 0 && g.Pinch is not null ? 1 : 0) + ((terms & FitTerms.Forward) != 0 && g.Forward is not null ? 1 : 0);
        double coldWeight = terms == FitTerms.PinchOff || terms == FitTerms.Forward || terms == FitTerms.Cold ? 1 : w.Cold;
        double k = Ratio(g);
        if ((terms & FitTerms.PinchOff) != 0 && g.Pinch is not null)
        {
            var piece = new List<double>();
            if (core.Length == 0) PinchOff(g.Pinch, st.B(g.Pinch), piece);
            else
            {
                double cgs = core[0] * k, cgd = core[1] * k, cds = _settings.PinchOffCds ? core[2] * k : 0;
                SharedPinchOff(g.Pinch, st.B(g.Pinch), piece, cgs, cgd, cds);
            }
            Append(r, piece, coldWeight / coldParts * share);
        }
        if ((terms & FitTerms.Forward) != 0 && g.Forward is not null)
        {
            var piece = new List<double>();
            if (core.Length == 0) Forward(g.Forward, st.B(g.Forward), piece);
            else
            {
                int m = _settings.PinchOffCds ? 3 : 2;
                (double, double)? moderate = _settings.ForwardVariant == ForwardVariant.Moderate ? (core[m] * k, core[m + 1] * k) : null;
                SharedForward(g.Forward, st.B(g.Forward), piece, moderate, k);
            }
            Append(r, piece, coldWeight / coldParts * share);
        }
        if ((terms & FitTerms.Physical) != 0 && w.Physical > 0)
        {
            // A hinge, not a share of the cost: zero while every capacitance is positive, and strong enough past it to act
            // as a constraint (the coupling penalty's factor of 10), whatever the number of points.
            double scale = 10 * Math.Sqrt(w.Physical * share);
            foreach (var p in g.Every)
            {
                var c = IntrinsicCapacitances(p, st.B(p));
                for (int i = 0; i < 3; i++) r.Add(scale * Math.Max(0, -c[i]) / g.EveryScale);
            }
            // With NonNegativeDelay, the same hinge on the transconductance delay: τ = −Cm/Gm below zero — an output that
            // answers before its input — is what a too-large series inductance leaves when it is taking up the core's real
            // delay (and Ri·Cgs), which a flatness term that asks for G + jωC reads as a frequency dependence to be removed.
            if (_settings.NonNegativeDelay)
            {
                foreach (var p in g.Driven)
                {
                    var c = IntrinsicCapacitances(p, st.B(p));
                    if (c[4] > 0) r.Add(scale * Math.Max(0, c[3]) / g.EveryScale);
                }
            }
        }
        if ((terms & FitTerms.SmallSignal) != 0 && w.SmallSignal > 0 && active.Length > 0)
        {
            var piece = new List<double>();
            foreach (var p in active) SmallSignal(p, st.B(p), piece);
            Append(r, piece, w.SmallSignal * share);
        }
        r.AddRange(st.Penalties);
    }

    /// <summary>The largest coupling factor a trial point is solved at; above it the excess is the penalty.</summary>
    internal const double MaxCoupling = 0.999;

    private static void Append(List<double> r, List<double> piece, double weight)
    {
        if (piece.Count == 0 || weight == 0) return;
        double scale = Math.Sqrt(weight / piece.Count);
        foreach (double x in piece) r.Add(scale * x);
    }

    private static C2 Deembed(NetworkBlocks b, C2 y) => NetworkAlgebra.Deembed(b.Aa, b.Ab, b.Ba, b.Bb, y).YInt;

    private static C2 Embed(NetworkBlocks b, C2 yCore) => NetworkAlgebra.Embed(b.Aa, b.Ab, b.Ba, b.Bb, yCore);

    /// <summary>The extrinsic Y of the network around a core given by its IMPEDANCE, finite for a short:
    /// <c>Y_aa − Y_ab Z (I + Y_bb Z)⁻¹ Y_ba</c>.</summary>
    private static C2 EmbedZ(NetworkBlocks b, C2 zCore) => b.Aa - b.Ab * (zCore * (C2.Identity + b.Bb * zCore).Inverse()) * b.Ba;

    private static double W(double f) => 2 * Math.PI * f;

    /// <summary>The largest |Im Y_ij| / ω of the measurement at its lowest frequency — the point's capacitance scale.</summary>
    private static double CapScale(FitPoint p, int k) =>
        Math.Max(1e-18, new[] { p.Y[k].A, p.Y[k].B, p.Y[k].C, p.Y[k].D }.Max(c => Math.Abs(c.Imaginary)) / W(p.F[k]));

    /// <summary>The intrinsic G and C at each band frequency, and their band means.</summary>
    private static (double[][] G, double[][] C, double[] Gm, double[] Cm) Lumped(FitPoint p, NetworkBlocks[] b, int[] idx)
    {
        var g = new double[4][];
        var c = new double[4][];
        for (int e = 0; e < 4; e++) { g[e] = new double[idx.Length]; c[e] = new double[idx.Length]; }
        for (int t = 0; t < idx.Length; t++)
        {
            int k = idx[t];
            var y = Deembed(b[k], p.Y[k]);
            double w = W(p.F[k]);
            Complex[] e4 = [y.A, y.B, y.C, y.D];
            for (int e = 0; e < 4; e++) { g[e][t] = e4[e].Real; c[e][t] = e4[e].Imaginary / w; }
        }
        return (g, c, [.. g.Select(x => x.Average())], [.. c.Select(x => x.Average())]);
    }

    /// <summary>At most this many of the flatness band's frequencies give the physical term's band means.</summary>
    private const int PhysicalFrequencies = 8;

    /// <summary>Term (d): the de-embedded Cgs = C11 + C12, Cgd = −C12 and Cds = C22 + C12 of <paramref name="p"/>, then
    /// Cm = C21 − C12 and Gm = Re Y21 (τ = −Cm/Gm), each the mean over up to <see cref="PhysicalFrequencies"/> frequencies of the
    /// flatness band.</summary>
    private double[] IntrinsicCapacitances(FitPoint p, NetworkBlocks[] b)
    {
        var band = BandIndices(p, _flatBand);
        int step = Math.Max(1, (int)Math.Ceiling(band.Length / (double)PhysicalFrequencies));
        var idx = band.Where((_, i) => i % step == 0).ToArray();
        var (_, _, gm, cm) = Lumped(p, b, idx);
        return [cm[0] + cm[1], -cm[1], cm[3] + cm[1], cm[2] - cm[1], gm[2]];
    }

    /// <summary>A driven point's measured low-frequency Re Y21 at or above this share of its size's largest is one the delay
    /// hinge reads.</summary>
    internal const double DrivenGm = 0.1;

    /// <summary>A driven point whose measured low-frequency Re Y22 is at most this share of its Re Y21 is in saturation. The knee's
    /// points (gds/gm 0.3 to 3) read −Cm/Gm slightly negative through any network, and a hinge on them took Ls to zero.</summary>
    internal const double SaturatedGds = 0.2;

    /// <summary>A negative capacitance smaller than this share of the data's capacitance scale is the hinge's own boundary,
    /// where the fit holds a constrained one: it is not reported.</summary>
    private const double NegligibleCapacitance = 1e-3;

    /// <summary>The intrinsic capacitances the fitted network leaves negative, as report lines (none when all are positive).</summary>
    internal IReadOnlyList<string> NegativeCapacitances(double[] coords)
    {
        var all = _v.Compose(Net(coords));
        var lines = new List<string>();
        foreach (var g in _groups)
        {
            var st = Prepare(all, g);
            var worst = new double[3];
            var count = new int[3];
            foreach (var p in g.Every)
            {
                var c = IntrinsicCapacitances(p, st.B(p));
                for (int i = 0; i < 3; i++)
                    if (c[i] < -NegligibleCapacitance * g.EveryScale) { count[i]++; worst[i] = Math.Min(worst[i], c[i]); }
            }
            string who = _groups.Length > 1 ? $"The {g.Size} size: " : "";
            string[] names = ["Cgs", "Cgd", "Cds"];
            for (int i = 0; i < 3; i++)
                if (count[i] > 0)
                    lines.Add($"{who}the de-embedded {names[i]} is negative at {count[i]} of the {g.Every.Length} bias(es) where the channel is not a resistor, down to " +
                              $"{G(worst[i] * 1e15)} fF. No device has a negative one: the network is wrong — most often Rs, Rd and Ls with no cold point to place them (reference model-data, Pitfalls).");
            int late = 0;
            double least = 0;
            foreach (var p in g.Driven)
            {
                var c = IntrinsicCapacitances(p, st.B(p));
                if (!(c[4] > 0) || c[3] <= NegligibleCapacitance * g.EveryScale) continue;
                late++;
                least = Math.Min(least, -c[3] / c[4]);
            }
            if (late > 0)
                lines.Add($"{who}the de-embedded transconductance delay τ = −Cm/Gm is negative at {late} of the {g.Driven.Length} saturated bias(es), down to " +
                          $"{G(least * 1e12)} ps. No device answers before it is driven: a series inductance is too large — most often Ld — taking up the core's real delay (reference model-data, Pitfalls).");
        }
        return lines;
    }

    /// <summary>Term (a): each of Re Y_ij and Im Y_ij/ω about its band mean, over the point's admittance scale.</summary>
    private void Flatness(FitPoint p, NetworkBlocks[] b, List<double> r)
    {
        var idx = BandIndices(p, _flatBand);
        var (g, c, gm, cm) = Lumped(p, b, idx);
        double cs = CapScale(p, idx[0]);
        double gs = Math.Max(new[] { p.Y[idx[0]].A, p.Y[idx[0]].B, p.Y[idx[0]].C, p.Y[idx[0]].D }.Max(x => Math.Abs(x.Real)),
                             W(Math.Sqrt(p.F[idx[0]] * p.F[idx[^1]])) * cs);
        for (int t = 0; t < idx.Length; t++)
            for (int e = 0; e < 4; e++)
            {
                r.Add((g[e][t] - gm[e]) / gs);
                r.Add((c[e][t] - cm[e]) / cs);
            }
    }

    /// <summary>Term (c): S of the band-mean G + jωC through the network, against the measurement at every frequency.</summary>
    private void SmallSignal(FitPoint p, NetworkBlocks[] b, List<double> r)
    {
        var (_, _, gm, cm) = Lumped(p, b, BandIndices(p, _flatBand));
        for (int k = 0; k < p.F.Length; k++)
        {
            var jw = new Complex(0, W(p.F[k]));
            var core = new C2(gm[0] + jw * cm[0], gm[1] + jw * cm[1], gm[2] + jw * cm[2], gm[3] + jw * cm[3]);
            var d = NetworkAlgebra.YToS(Embed(b[k], core), p.Z0) - p.S[k];
            foreach (var x in new[] { d.A, d.B, d.C, d.D }) { r.Add(x.Real); r.Add(x.Imaginary); }
        }
    }

    /// <summary>Term (b), pinch-off: the reciprocal capacitive core fitted in closed form, embedded, against the measured Y
    /// over ωC_scale.</summary>
    private void PinchOff(FitPoint p, NetworkBlocks[] b, List<double> r)
    {
        var idx = BandIndices(p, _coldBand);
        var (_, _, _, cm) = Lumped(p, b, idx);
        // Least squares of C11 = Cgs + Cgd, C12 = C21 = −Cgd, C22 = Cgd + Cds over the band; Cds = 0 unless PinchOffCds,
        // when C22 gives it and the two transfer terms give Cgd.
        double cgd = _settings.PinchOffCds ? -(cm[1] + cm[2]) / 2 : (cm[3] - cm[1] - cm[2]) / 3, cgs = cm[0] - cgd;
        double cds = _settings.PinchOffCds ? cm[3] - cgd : 0;
        double cs = CapScale(p, idx[0]);
        foreach (int k in idx)
        {
            double w = W(p.F[k]);
            var jw = new Complex(0, w);
            var core = new C2(jw * (cgs + cgd), -jw * cgd, -jw * cgd, jw * (cgd + cds));
            var d = Embed(b[k], core) - p.Y[k];
            foreach (var x in new[] { d.A, d.B, d.C, d.D }) { r.Add(x.Real / (w * cs)); r.Add(x.Imaginary / (w * cs)); }
        }
    }

    /// <summary>Term (b), forward gate: the collapsed (extreme) or Fig. 5.17 (moderate) core, embedded, against the measured
    /// Z over the point's impedance scale.</summary>
    private void Forward(FitPoint p, NetworkBlocks[] b, List<double> r)
    {
        var idx = BandIndices(p, _coldBand);
        double zs = 1e-3;
        foreach (int k in idx) zs = Math.Max(zs, p.Y[k].Inverse().MaxAbs);

        double rch = _settings.ChannelResistance ?? 0;
        double g1 = 0, c1 = 0;
        if (_settings.ForwardVariant == ForwardVariant.Moderate)
            (g1, c1) = ModerateCore(p, b, idx);
        foreach (int k in idx)
        {
            C2 zCore = default;
            if (_settings.ForwardVariant == ForwardVariant.Moderate)
            {
                var z1 = 1 / new Complex(g1, W(p.F[k]) * c1);
                zCore = new C2(z1 + rch / 3, rch / 2, rch / 2, rch);
            }
            var d = EmbedZ(b[k], zCore).Inverse() - p.Y[k].Inverse();
            foreach (var x in new[] { d.A, d.B, d.C, d.D }) { r.Add(x.Real / zs); r.Add(x.Imaginary / zs); }
        }
    }

    /// <summary>
    /// MC-FAM, pinch-off: the shared core at this size, embedded, against the point AS MEASURED — a converted point's model
    /// converted into the configuration it was measured in, never its data into common source, whose gate entries are noise
    /// behind a large gate-bias resistor — over ωC_scale of the measurement.
    /// </summary>
    private void SharedPinchOff(FitPoint p, NetworkBlocks[] b, List<double> r, double cgs, double cgd, double cds)
    {
        var idx = BandIndices(p, _coldBand);
        var y = p.Converted ? p.YAsMeasured : p.Y;
        double cs = Math.Max(1e-18, new[] { y[idx[0]].A, y[idx[0]].B, y[idx[0]].C, y[idx[0]].D }.Max(c => Math.Abs(c.Imaginary)) / W(p.F[idx[0]]));
        foreach (int k in idx)
        {
            double w = W(p.F[k]);
            var jw = new Complex(0, w);
            var model = Embed(b[k], new C2(jw * (cgs + cgd), -jw * cgd, -jw * cgd, jw * (cgd + cds)));
            if (p.Converted) model = TerminalConfiguration.Convert(model, MeasuredConfiguration.CommonSource, p.As);
            var d = model - y[k];
            foreach (var x in new[] { d.A, d.B, d.C, d.D }) { r.Add(x.Real / (w * cs)); r.Add(x.Imaginary / (w * cs)); }
        }
    }

    /// <summary>MC-FAM, forward gate: the collapsed or moderate core at this size, embedded, its impedance against the point's
    /// as measured, over the measurement's impedance scale. The channel resistance is the base device's, divided by the
    /// size's periphery ratio as the core is.</summary>
    private void SharedForward(FitPoint p, NetworkBlocks[] b, List<double> r, (double G1, double C1)? moderate, double ratio)
    {
        var idx = BandIndices(p, _coldBand);
        var y = p.Converted ? p.YAsMeasured : p.Y;
        double zs = 1e-3;
        foreach (int k in idx) zs = Math.Max(zs, y[k].Inverse().MaxAbs);
        double rch = (_settings.ChannelResistance ?? 0) / ratio;
        foreach (int k in idx)
        {
            C2 zCore = default;
            if (moderate is { } m)
            {
                var z1 = 1 / new Complex(m.G1, W(p.F[k]) * m.C1);
                zCore = new C2(z1 + rch / 3, rch / 2, rch / 2, rch);
            }
            var model = EmbedZ(b[k], zCore);
            if (p.Converted) model = TerminalConfiguration.Convert(model, MeasuredConfiguration.CommonSource, p.As);
            var d = model.Inverse() - y[k].Inverse();
            foreach (var x in new[] { d.A, d.B, d.C, d.D }) { r.Add(x.Real / zs); r.Add(x.Imaginary / zs); }
        }
    }

    /// <summary>The moderate forward core's G1 and C1 in closed form: 1/Z1 = G1 + jωC1, with Z1 = Z_int,11 − Rch/3, linear in
    /// both, averaged over the band.</summary>
    private (double G1, double C1) ModerateCore(FitPoint p, NetworkBlocks[] b, int[] idx)
    {
        double rch = _settings.ChannelResistance ?? 0;
        double g1 = 0, c1 = 0;
        foreach (int k in idx)
        {
            var y1 = 1 / (Deembed(b[k], p.Y[k]).Inverse().A - rch / 3);
            g1 += y1.Real;
            c1 += y1.Imaginary / W(p.F[k]);
        }
        return (g1 / idx.Length, c1 / idx.Length);
    }

    // ── Driving the ask/tell algorithms ───────────────────────────────────────

    private BoxLeastSquares Lsq(FitTerms terms) => new(_coords, v => Residuals(_v.Compose(Net(v)), Core(v), terms), _counter);

    private Solved Polish(double[] from, int[] coords, FitTerms terms, RunControl? rc) => Lsq(terms).Polish(from, coords, rc);

    private double Cost(double[] freeValues, FitTerms terms) => Lsq(terms).Cost(freeValues);

    // ── The methods ───────────────────────────────────────────────────────────

    public NetworkFitResult Fit(RunControl? rc)
    {
        var (values, spreads, terms) = Solve(Start, rc);
        rc?.ThrowIfCancellationRequested();
        return Result(values, spreads, terms);
    }

    /// <summary>The terms the fit's last stage minimises: the cold models, or the multi-bias cost.</summary>
    internal FitTerms FinalTerms => _settings.Method == NetworkFitMethod.ColdFet
        ? FitTerms.Cold
        : FitTerms.Flatness | FitTerms.SmallSignal | FitTerms.Physical | (_settings.Weights.Cold > 0 ? FitTerms.Cold : FitTerms.None);

    /// <summary>The document's method from <paramref name="start"/> (free values): the cold-FET alternation, then the
    /// multi-bias search, as the settings say.</summary>
    internal (double[] Values, double[] Spreads, FitTerms Terms) Solve(double[] start, RunControl? rc)
    {
        double[] values = start;
        var spreads = new double[_coords.Length];
        var terms = FitTerms.Cold;
        if (_settings.Method != NetworkFitMethod.MultiBias)
            values = ColdFetDirect(values, rc);
        if (_settings.Method != NetworkFitMethod.ColdFet)
        {
            terms = FinalTerms;
            (values, spreads) = MultiBias(values, terms, rc);
        }
        return (values, spreads, terms);
    }

    /// <summary>The result at <paramref name="values"/>: the cost, the identifiability report and every variable's value.</summary>
    internal NetworkFitResult Result(double[] values, double[] spreads, FitTerms terms)
    {
        double cost = Cost(values, terms);
        // Every trial point failed — the network cannot be solved anywhere the search went — so there is no solution to
        // report on, and a cost of +∞ is no number the document can hold.
        if (!double.IsFinite(cost))
            throw new ModelingException("Network", "the network could not be solved at any trial point; check its schematic and its variables' ranges.");
        var report = Identify(values, spreads, terms);
        var notes = _settings.Method == NetworkFitMethod.ColdFet ? _notes : [.. _notes, .. NegativeCapacitances(values)];
        return new NetworkFitResult(_v.Named(_v.Compose(Net(values))), report, _settings, _settings.Method, cost,
                                    notes, _counter.Count);
    }

    /// <summary>Every coordinate's start: the network's, then the core's at that network.</summary>
    internal double[] Start
    {
        get
        {
            var net = _v.FreeStart;
            return _core.Length == 0 ? net : [.. net, .. CoreStart(net)];
        }
    }

    /// <summary>The cost with every variable at <paramref name="named"/>'s value (the start's where it names none), bounds
    /// and ties not applied — a network carried here from elsewhere, compared as it is.</summary>
    internal double CostOfAll(IReadOnlyDictionary<string, double> named, FitTerms terms)
    {
        var all = _v.Compose(_v.FreeStart);
        for (int i = 0; i < all.Length; i++)
            if (named.TryGetValue(_v.Vars[i].Name, out double v)) all[i] = v;
        try
        {
            if (_core.Length == 0) return Residuals(all, [], terms).Sum(x => x * x);
            // A family's core is whatever suits that network best: polished alone, the network held.
            var lsq = new BoxLeastSquares(_core.Select((c, j) => c with { Index = j }).ToArray(), c => Residuals(all, c, terms), _counter);
            var from = CoreStartAll(all);
            return lsq.Polish(from, lsq.All, null).Cost;
        }
        catch (Exception ex) when (BoxLeastSquares.Failure(ex)) { return double.PositiveInfinity; }
    }

    /// <summary>Each size's own cost at <paramref name="coords"/>, its terms unweighted by the share — which size the family
    /// fits worst.</summary>
    internal IReadOnlyList<(DeviceSize? Size, double Cost)> GroupCosts(double[] coords, FitTerms terms)
    {
        var all = _v.Compose(Net(coords));
        var core = Core(coords);
        var list = new List<(DeviceSize?, double)>();
        foreach (var g in _groups)
        {
            var r = new List<double>();
            GroupResiduals(g, Prepare(all, g), terms, 1, core, r);
            list.Add((g.Size, r.Sum(x => x * x)));
        }
        return list;
    }

    /// <summary>The cost at free values <paramref name="values"/>.</summary>
    internal double CostAt(double[] values, FitTerms terms) => Cost(values, terms);

    /// <summary>Levenberg–Marquardt over the free coordinates <paramref name="coords"/> from <paramref name="from"/>.</summary>
    internal Solved PolishAt(double[] from, int[] coords, FitTerms terms, RunControl? rc) => Polish(from, coords, terms, rc);

    /// <summary>The free values that put every variable at <paramref name="named"/>'s value where it names one (inside its
    /// box), the start's elsewhere.</summary>
    internal double[] FreeFrom(IReadOnlyDictionary<string, double> named)
    {
        var start = _v.FreeStart;
        for (int j = 0; j < _v.Free.Length; j++)
        {
            var c = _v.Free[j];
            if (named.TryGetValue(c.Name, out double v) && double.IsFinite(v)) start[j] = c.Decode(c.Encode(v));
        }
        return _core.Length == 0 ? start : [.. start, .. CoreStart(start)];
    }

    /// <summary>R-mc5-1.1: the capacitances from the pinch-off point, then the series elements from the forward point,
    /// alternated until a round moves no value by more than 1e-7 of itself (at most eight rounds), then both together.</summary>
    private double[] ColdFetDirect(double[] values, RunControl? rc)
    {
        int[] caps = [.. Enumerable.Range(0, _coords.Length).Where(j => _coords[j].Kind == NetworkElementKind.Capacitance)];
        int[] series = [.. Enumerable.Range(0, _coords.Length).Where(j => _coords[j].Kind is NetworkElementKind.Resistance
                                                                     or NetworkElementKind.Inductance or NetworkElementKind.Mutual)];
        const int rounds = 8;
        for (int round = 0; round < rounds; round++)
        {
            var before = (double[])values.Clone();
            rc?.BeginStage($"Cold-FET round {round + 1}: pinch-off", 0, "evaluation(s)");
            values = Polish(values, caps, FitTerms.PinchOff, rc).Free;
            rc?.BeginStage($"Cold-FET round {round + 1}: forward gate", 0, "evaluation(s)");
            values = Polish(values, series, FitTerms.Forward, rc).Free;
            double moved = 0;
            for (int j = 0; j < values.Length; j++)
                moved = Math.Max(moved, Math.Abs(values[j] - before[j]) / Math.Max(Math.Abs(before[j]), 1e-300));
            if (moved < 1e-7) break;
        }
        // The alternation zig-zags along a valley two steps share — the moderate core's R1 against Rg — so it ends with
        // both cold terms polished together over every free variable, a unit-less one (neither step's) included.
        rc?.BeginStage("Cold-FET: both points", 0, "evaluation(s)");
        return Polish(values, Lsq(FitTerms.Cold).All, FitTerms.Cold, rc).Free;
    }

    /// <summary>R-mc5-1.2, R-mc5-3: per start a seeded global search over every free variable, polished by
    /// Levenberg–Marquardt; the best start wins and the polished starts' spread is kept.</summary>
    private (double[] Values, double[] Spread) MultiBias(double[] from, FitTerms terms, RunControl? rc)
    {
        int budget = _settings.Budget ?? NetworkFitSettings.DefaultBudgetPerCoordinate * _coords.Length;
        return Lsq(terms).MultiStart(from, _settings.Starts, _settings.Seed, _settings.Algorithm, budget, rc);
    }

    // ── Identifiability (R-mc5-4) ─────────────────────────────────────────────

    private IdentifiabilityReport Identify(double[] values, double[] spreads, FitTerms terms) =>
        Lsq(terms).Identify(values, spreads, _settings.PoorRelativeError, _settings.PoorCorrelation);

    private static string G(double v) => v.ToString("G4", CultureInfo.InvariantCulture);
}
