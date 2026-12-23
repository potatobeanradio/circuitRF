// The charge constituents, Qg and Qd, from the intrinsic capacitances (brief-modelcomposer-8 R-mc8-1 … R-mc8-4;
// overview D4, D7, D13).
//
//   1. The training data are C11, C12 (Qg's row) and C21, C22 (Qd's) at each intrinsic S point, averaged over MC-4's
//      flatness band with flagged frequencies left out; a point whose diagonal flatness is poor weighs less. A capacitance
//      table (MC-20) arrives through the same intrinsic cubes, at one frequency and flat, so each of its points weighs one.
//      One trap state, as for the currents. With S data at two or more temperatures an ANN charge takes T as an input (MC-9
//      R-mc9-1, [X10] eqs. 1.1 and 1.5), each point at its ambient — its junction temperature with self-heating.
//   2. Both charges are zero at the anchor — the arbitrary constant of [P1] §6.3.4.
//   3. Each charge is an ANN trained on its two partial derivatives by the adjoint method (the default, [P1] §6.3.6) —
//      at the measured biases and, between them, at the gaps' points, held to the data's interpolant (GapTargets) — a
//      table from the line integrals of [P1] eqs. 6.30/6.31 over an interpolant of the capacitances, or an equation
//      fitted to its derivatives. Or, as an advanced option, both come from [I11]'s drift decomposition.
//   4. The report: each capacitance's RMS error against the model's ∂Q/∂v, a table's two-path difference.
//
// With no S, Y or capacitance data (MC-18) nothing is fitted: the charges are the Linear template at the capacitances the
// settings type (zero by default), and typed values beside such data are refused rather than let discard it.
//
// The result goes to the .cmc's Steps.Charge; arrays to <name>.cmc-cache/charge/. Cancelled, nothing is written.

using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Devices.Composed.Traps;
using CircuitRF.Engine;
using CircuitRF.Engine.Modeling;
using CircuitRF.Engine.Modeling.Ann;
using RfCore.Data;

namespace CircuitRF.Design.Modeling;

/// <summary>A fitted charge step: what the document records, the arrays it names, and the settings it was fitted with.</summary>
public sealed record ChargeFitResult(ChargeFitSettings Settings, ChargeFitRecord Record,
                                     IReadOnlyDictionary<string, DataCube> Arrays);

/// <summary>
/// The capacitances a charge fit trains on and check (a) reads (R-mc8-1): at each intrinsic point, the four elements of
/// the capacitance matrix (<c>Cij = ∂Qi/∂vj</c>, <c>i, j</c> = gate, drain) and the point's weight; the points' hull.
/// </summary>
public sealed record ChargeData
{
    public required IReadOnlyList<(double Vgs, double Vds)> X { get; init; }
    public required double[] C11 { get; init; }
    public required double[] C12 { get; init; }
    public required double[] C21 { get; init; }
    public required double[] C22 { get; init; }
    public required double[] Weight { get; init; }
    public required TrainingDomain Domain { get; init; }
    /// <summary>The lowest temperature of the points, °C — their only one when <see cref="T"/> is null.</summary>
    public double TemperatureC { get; init; } = 25;
    /// <summary>Each point's temperature, °C, when the points span two or more (MC-9); null at one temperature.</summary>
    public double[]? T { get; init; }
    /// <summary>Whether <see cref="T"/> is the ambient, the charges' <c>Tamb</c> input, and not the channel's temperature.</summary>
    public bool Ambient { get; init; }
    /// <summary>Each point's channel temperature, °C, kept for a transit time's fitted current when <see cref="T"/> does not
    /// hold it.</summary>
    public double[]? ChannelC { get; init; }

    public bool HasT => T is not null;

    /// <summary>
    /// Each point: whether the channel conducts as a resistor there (<see cref="NetworkFit.ConductsAsResistor"/>), where no
    /// lumped drain capacitance is measured (a few pH of series inductance moves Cds by hundreds of fF): Qd's target Cds is
    /// held between zero and the largest Cds measured elsewhere there (<see cref="DrainC22"/>), and the drain row's error leaves those points out. Null when unknown
    /// (no intrinsic Y).
    /// </summary>
    public bool[]? Resistive { get; init; }

    /// <summary>Whether the points enclose an area of the bias plane. Fewer than three non-collinear points do not: the
    /// domain's polygon is then the points' extremes (one point, or a segment's two ends), which only an equation charge,
    /// global by construction, can be fitted over (MC-17). Nor does a hull narrower than <see cref="MinimumSpan"/> in either
    /// voltage: S measured at one drain voltage lands within microvolts of it after de-embedding (the residual current's drop
    /// across the access resistances), a hull of many vertices that is still one line.</summary>
    public bool SpansArea => Domain.Polygon.Count >= 3
        && Domain.Polygon.Max(p => p.Vgs) - Domain.Polygon.Min(p => p.Vgs) >= MinimumSpan
        && Domain.Polygon.Max(p => p.Vds) - Domain.Polygon.Min(p => p.Vds) >= MinimumSpan;

    /// <summary>The least extent, in volts, in each of vgs and vds of a hull that counts as an area (see <see cref="SpansArea"/>).</summary>
    public const double MinimumSpan = 0.05;

    /// <summary>MC-10: each point's trap states for <c>Qd</c> — null for a pulsed point beyond its trap-setting bias — when
    /// pulsed S-parameters give <c>Qd</c> its trap inputs; null when the charges are trap-independent.</summary>
    public double[]?[]? Phi { get; init; }
    /// <summary>The mapping <see cref="Phi"/> came from.</summary>
    public TrapMapping? Traps { get; init; }

    /// <summary><c>vgs, vds</c>, and <c>T</c> (or <c>Tamb</c>, <see cref="Ambient"/>) when the points span temperatures.</summary>
    public IReadOnlyList<string> Inputs => HasT ? [ComposedCoreProgram.Vgs, ComposedCoreProgram.Vds, Ambient ? ComposedCoreProgram.Tamb : ComposedCoreProgram.T]
                                                : ChargeFit.VoltageInputs;

    /// <summary>The same points, marked where the channel conducts as a resistor.</summary>
    public ChargeData WithResistive(bool[] resistive) => this with { Resistive = resistive };

    /// <summary>The same points with their temperatures dropped — what a temperature-independent charge is fitted to.</summary>
    public ChargeData Isothermal() => !HasT ? this : this with { T = null, Domain = Domain with { Box = [] } };

    /// <summary>The same points as trap-independent charges see them.</summary>
    public ChargeData Untrapped() => Phi is null ? this : this with { Phi = null, Traps = null };

    /// <summary>
    /// The points measured at the temperature nearest <paramref name="celsius"/> only — this data when it holds one. A set
    /// measured at several ambients puts several capacitances at one bias, and an interpolant through coincident sites
    /// is singular: the report's line integral over all of them read NaN.
    /// </summary>
    public ChargeData AtTemperature(double celsius)
    {
        if (!HasT) return this;
        double[] temps = T!;
        double nearest = temps.MinBy(t => Math.Abs(t - celsius));
        int[] keep = [.. Enumerable.Range(0, X.Count).Where(k => Math.Abs(temps[k] - nearest) < 0.5)];
        T[] Pick<T>(IReadOnlyList<T> v) => [.. keep.Select(k => v[k])];
        var x = Pick(X);
        return new ChargeData
        {
            X = x, C11 = Pick(C11), C12 = Pick(C12), C21 = Pick(C21), C22 = Pick(C22), Weight = Pick(Weight),
            Domain = DomainOf(x), TemperatureC = nearest, Phi = Phi is null ? null : Pick(Phi), Traps = Traps,
            Resistive = Resistive is null ? null : Pick(Resistive), ChannelC = ChannelC is null ? null : Pick(ChannelC),
        };
    }

    /// <summary>The span of <see cref="T"/>, °C.</summary>
    public (double Lo, double Hi) TSpan => HasT ? (T!.Min(), T!.Max()) : (TemperatureC, TemperatureC);

    /// <summary>Data at scattered points, every point weighing one unless <paramref name="weight"/> says otherwise.</summary>
    public static ChargeData Of(IReadOnlyList<(double Vgs, double Vds)> x, double[] c11, double[] c12, double[] c21,
                                double[] c22, double[]? weight = null, double temperatureC = 25) => new()
    {
        X = x, C11 = c11, C12 = c12, C21 = c21, C22 = c22, Weight = weight ?? [.. x.Select(_ => 1.0)],
        Domain = DomainOf(x), TemperatureC = temperatureC,
    };

    /// <summary>The points' hull; for points that span no area, their extremes (see <see cref="SpansArea"/>).</summary>
    private static TrainingDomain DomainOf(IReadOnlyList<(double Vgs, double Vds)> x)
    {
        try { return CurrentFit.Hull([.. x.Select(p => new[] { p.Vgs, p.Vds })]); }
        catch (ModelingException)
        {
            // Collinear (or coincident) points: their lexicographic first and last are the segment's two ends.
            var ordered = x.Distinct().OrderBy(p => p.Vgs).ThenBy(p => p.Vds).ToList();
            return new TrainingDomain(ordered.Count <= 1 ? ordered : [ordered[0], ordered[^1]], []);
        }
    }

    /// <summary>A charge's row: <c>(C11, C12)</c> for <c>Qg</c>, <c>(C21, C22)</c> for <c>Qd</c>.</summary>
    public (double[] C1, double[] C2) Row(bool gate) => gate ? (C11, C12) : (C21, DrainC22);

    /// <summary>
    /// C22 as Qd is fitted to it: where the channel conducts as a resistor (<see cref="Resistive"/>), the target
    /// Cds = C22 + C12 held between zero and the largest Cds measured where it does not (<see cref="ResistiveCdsCeiling"/>).
    /// The measured value is no measurement there either way — it can read hundreds of fF negative, or several times
    /// anything measured elsewhere — but leaving the points out let the model run away at the domain's edge, following a
    /// negative one put the model below zero, and following a large positive one put a step into Qd that its line
    /// integral carried to every bias beyond it.
    /// </summary>
    public double[] DrainC22
    {
        get
        {
            if (Resistive is null) return C22;
            double ceiling = ResistiveCdsCeiling;
            return [.. C22.Select((c, k) => Resistive[k] ? Math.Clamp(c, -C12[k], Math.Max(-C12[k], ceiling - C12[k])) : c)];
        }
    }

    /// <summary>The largest Cds = C22 + C12 at a point where the channel does not conduct as a resistor: the most a
    /// resistive point's target Cds may be (<see cref="DrainC22"/>). +∞ when every point is resistive, or none is known.</summary>
    public double ResistiveCdsCeiling
    {
        get
        {
            if (Resistive is null) return double.PositiveInfinity;
            double max = double.NegativeInfinity;
            for (int k = 0; k < C22.Length; k++)
                if (!Resistive[k] && double.IsFinite(C22[k] + C12[k])) max = Math.Max(max, C22[k] + C12[k]);
            return double.IsFinite(max) ? Math.Max(max, 0) : double.PositiveInfinity;
        }
    }

    internal double[][] Points => [.. X.Select(p => new[] { p.Vgs, p.Vds })];

    /// <summary>Each point over <see cref="Inputs"/>.</summary>
    internal double[][] PointsWithT => HasT ? [.. X.Select((p, k) => new[] { p.Vgs, p.Vds, T![k] })] : Points;

    /// <summary>The temperature a point's capacitances were measured at, °C.</summary>
    internal double TemperatureOf(int k) => T?[k] ?? TemperatureC;

    /// <summary>The channel's temperature at a point, °C.</summary>
    internal double ChannelOf(int k) => ChannelC?[k] ?? TemperatureOf(k);
}

public static class ChargeFit
{
    public const string StepName = "Charge";
    public const string CacheFolder = "charge";

    private static readonly IReadOnlyList<string> Inputs = [ComposedCoreProgram.Vgs, ComposedCoreProgram.Vds];
    internal static IReadOnlyList<string> VoltageInputs => Inputs;

    /// <summary>
    /// A network that joins each extrinsic pin to its intrinsic one through 1 µΩ: what a model built from the steps
    /// carries until the network step's own is exported (MC-11), so check (c) drives the core itself.
    /// </summary>
    internal const string IntrinsicNetwork =
        "define intrinsic (P1 P2 P3 P4 P5 P6)\nR:R1 P1 P4 R=1e-6\nR:R2 P2 P5 R=1e-6\nR:R3 P3 P6 R=1e-6\nend\n";

    // ── The document ──────────────────────────────────────────────────────────

    /// <summary>The step's settings in <paramref name="doc"/>, or the defaults.</summary>
    public static ChargeFitSettings Settings(CmcDocument doc) =>
        Step(doc)?["Settings"] is { } s ? ChargeFitSettings.Parse(s, $"Steps.{StepName}.Settings") : ChargeFitSettings.Default;

    /// <summary>The step's recorded result, or null when it has not been run.</summary>
    public static ChargeFitRecord? Record(CmcDocument doc) =>
        Step(doc)?["Result"] is { } r ? ChargeFitRecord.Parse(r, $"Steps.{StepName}.Result") : null;

    /// <summary>
    /// The last fit in one line (MC-15 R-mc15-1): <c>Qg: ANN 2×8 · Qd: Table · C error 1.2 %</c> — each charge's method and the
    /// largest of the capacitance errors, % of each capacitance's range. Null before a fit.
    /// </summary>
    public static string? Summary(CmcDocument doc)
    {
        if (Record(doc) is not { } r) return null;
        if (r.Typed is { } typed) return $"typed · {typed.Text}";
        var s = Settings(doc);
        var parts = new List<string>
        {
            $"Qg: {CurrentFit.MethodText(r.Qg.Method, s.Qg.Hidden)}",
            $"Qd: {CurrentFit.MethodText(r.Qd.Method, s.Qd.Hidden)}",
        };
        if (r.Errors.Count > 0) parts.Add($"C error {G(100 * r.Errors.Values.Max(e => e.Relative))} %");
        return string.Join(" · ", parts);
    }

    /// <summary>The block's keys checked and parsed — <see cref="CmcFile.Validate"/>'s call.</summary>
    public static void Validate(CmcDocument doc)
    {
        if (Step(doc) is not { } o) return;
        CmcExtrinsic.Only(o, $"Steps.{StepName}", ["Network", "Settings", "Result", CmcStamps.DataKey]);
        Settings(doc);
        Record(doc);
    }

    /// <summary>The document with <paramref name="settings"/> as the step's settings; a recorded result is kept.</summary>
    public static CmcDocument WithSettings(CmcDocument doc, ChargeFitSettings settings)
    {
        var steps = StepsCopy(doc);
        var o = steps[StepName] as JsonObject ?? new JsonObject();
        steps[StepName] = o;
        o["Settings"] = settings.ToJson();
        return doc with { Steps = steps };
    }

    /// <summary>The document with <paramref name="result"/> recorded, through the network it was computed with.</summary>
    public static CmcDocument Apply(CmcDocument doc, ChargeFitResult result)
    {
        var steps = StepsCopy(doc);
        steps[StepName] = new JsonObject
        {
            ["Network"] = NetworkFit.Digest(CmcExtrinsic.Network(doc)),
            ["Settings"] = result.Settings.ToJson(),
            ["Result"] = result.Record.ToJson(),
        };
        return doc with { Steps = steps };
    }

    private static JsonObject? Step(CmcDocument doc) =>
        doc.Steps is JsonObject s && s[StepName] is { } n ? CmcExtrinsic.Obj(n, $"Steps.{StepName}") : null;

    private static JsonObject StepsCopy(CmcDocument doc) =>
        doc.Steps is JsonObject s ? (JsonObject)JsonNode.Parse(s.ToJsonString())! : new JsonObject();

    /// <summary>
    /// Reads the <c>.cmc</c>, fits with its settings, writes the arrays and the document — what the window and the
    /// <c>model</c> verb both call. Cancelled, nothing is written.
    /// </summary>
    public static ChargeFitResult FitFile(string cmcPath, RunControl? rc = null)
    {
        var doc = CmcFile.Read(cmcPath);
        var data = new CmcCache(cmcPath).Open(doc, rc).Data;
        var intrinsic = new IntrinsicExtraction(cmcPath).Run(doc, data, rc: rc);
        var settings = Settings(doc);
        bool toS = HasData(doc, intrinsic) && settings.Typed is null && ChargeSFit.Applies(doc, intrinsic, settings);
        if (settings.Transit is not null && TransitRefusal(doc, settings) is { } late) throw new ModelingException(StepName, late);
        var current = (settings.Drift is null && settings.Transit is null && !toS) || !HasData(doc, intrinsic) ? null : CurrentFit.Load(cmcPath, doc)
            ?? throw new ModelingException(StepName, toS
                ? "a common-gate set's charges are fitted to its S-parameters, which read the fitted currents; fit the currents first."
                : settings.Drift is null ? NoCurrentForTransit : "the drift charge reads the fitted Id; fit the currents first.");
        var result = Run(doc, data, intrinsic, settings, current, rc);
        // brief-mc-cg R-mccg-5: a set measured common gate compares the model converted into its configuration, never the data.
        if (toS) result = ChargeSFit.Refine(cmcPath, doc, data, intrinsic, result, current!, rc);
        rc?.ThrowIfCancellationRequested();
        CurrentFit.WriteArrays(cmcPath, CacheFolder, result.Record.Arrays, result.Arrays);
        CmcFile.Write(cmcPath, CmcStamps.Stamp(Apply(doc, result), StepName, CmcStamps.DataDigest(cmcPath, doc), cmcPath));
        return result;
    }

    /// <summary>Whether the record's arrays are in the cache (<see cref="CurrentFit.HasArrays"/>).</summary>
    public static bool HasArrays(string cmcPath, CmcDocument doc) =>
        Record(doc) is { } record && CurrentFit.ArraysPresent(cmcPath, CacheFolder, record.Arrays);

    /// <summary>The recorded step and its arrays from the cache; null when there is no record, or its arrays are not in the
    /// cache (derived data: run the step again).</summary>
    public static ChargeFitResult? Load(string cmcPath, CmcDocument doc) =>
        Record(doc) is { } record && CurrentFit.ReadArrays(cmcPath, CacheFolder, record.Arrays) is { } arrays
            ? new ChargeFitResult(Settings(doc), record, arrays)
            : null;

    // ── What a setting needs: the reason it does not apply, which the window shows and disables its control with ──

    private const string NoCurrentForTransit = "the transit time delays the fitted Id; fit the currents first.";

    /// <summary>Why a transit time cannot be modelled, or null: the core delays one channel current (<c>Core.TransitTime</c>).</summary>
    public static string? TransitRefusal(CmcDocument doc, ChargeFitSettings settings) =>
        settings.Drift is not null ? "a transit time is not combined with a drift charge."
        : CurrentFit.Settings(doc).Dispersion is not null ? "a transit time is not combined with DC/RF dispersion (Current step)."
        : TrapFit.Settings(doc).Shifted ? $"a transit time is not combined with the {ModelTraps.Shift} coupling (Traps step)." : null;

    /// <summary>Why <see cref="ChargeFitSettings.TrappedQg"/> does not apply, or null. Pulsed S that gives a state no level is
    /// the fit's to refuse, once the data is read.</summary>
    public static string? TrappedQgRefusal(CmcDocument doc, ChargeFitSettings settings)
    {
        if (settings.Drift is not null) return "a drift charge takes no trap state.";
        if (settings.Qg.Method != ChargeMethod.ANN) return "needs an ANN Qg.";
        var traps = TrapFit.Settings(doc);
        if (!traps.Modelled) return "needs a trap model (Traps step).";
        if (traps.Shifted) return "needs the Trained coupling (Traps step).";
        return Named(doc, settings).Any(s => s.Kind == DataSetKind.PulsedSParams) ? null : "needs pulsed S-parameters.";
    }

    /// <summary>Why the charges have no temperature input to choose, or null. <paramref name="data"/> is empty until the
    /// document's data is open; the temperatures are then not asked.</summary>
    public static string? TemperatureRefusal(CmcDocument doc, ChargeFitSettings settings, IReadOnlyDictionary<string, NormalisedData> data)
    {
        if (settings.Drift is not null || (settings.Qg.Method != ChargeMethod.ANN && settings.Qd.Method != ChargeMethod.ANN))
            return "only an ANN charge takes a temperature.";
        if (!ThermalFit.Heating(doc).SelfHeating) return "the two are the same without self-heating (Thermal step).";
        return data.Count > 0 && CurrentFit.Temperatures(Named(doc, settings), data).Count < 2
            ? "needs S data at two or more temperatures." : null;
    }

    /// <summary>The sets the charges can come from, by kind: those the settings name, or every one.</summary>
    private static List<CmcDataSet> Named(CmcDocument doc, ChargeFitSettings settings) =>
        [.. doc.DataSets.Where(s => s.Kind is DataSetKind.SParams or DataSetKind.PulsedSParams or DataSetKind.SimulatedTables
                                    && (settings.DataSets.Count == 0 || settings.DataSets.Contains(s.Name)))];

    // ── Training data (R-mc8-1) ───────────────────────────────────────────────

    /// <summary>
    /// Refuses <paramref name="data"/> when it holds fewer points than the chosen methods need (R-mc17-2): an ANN or Table
    /// charge, or the drift decomposition, needs <see cref="SurfaceMinimum"/> over an area of the bias plane; an equation
    /// needs as many targets as free parameters, which its fit checks once it knows them. Never a switch of method (R-mc17-3).
    /// </summary>
    internal static void Require(ChargeData data, ChargeFitSettings settings)
    {
        if (settings.Drift is not null)
        {
            if (data.X.Count < SurfaceMinimum || !data.SpansArea)
                throw new ModelingException(StepName, $"{data.X.Count} usable S point(s); the drift charge needs at least {SurfaceMinimum} across the bias plane — the Linear equation fits from one.");
            return;
        }
        foreach (var m in new[] { settings.Qg.Method, settings.Qd.Method }.Distinct())
            if (Refusal(m, data.X.Count, data.SpansArea) is { } why) throw new ModelingException(StepName, why);
        if (data.Phi is not null && settings.Qd.Method == ChargeMethod.ANN && data.Phi.Count(r => r is not null) is var used and < SurfaceMinimum)
            throw new ModelingException(StepName, $"{used} S point(s) with a trap state; Qd needs at least {SurfaceMinimum}.");
    }

    /// <summary>What an ANN or Table charge (and the drift decomposition) needs: this many points over an area of the bias
    /// plane. An equation needs as many targets as free parameters instead — two per point (R-mc17-2).</summary>
    public const int SurfaceMinimum = 4;

    /// <summary>
    /// Why <paramref name="method"/> cannot be fitted to <paramref name="points"/> usable S points, or null when it can
    /// (R-mc17-2) — the refusal a fit gives and the window's tooltip on the method. An equation is checked against its own
    /// parameter count when it is fitted.
    /// </summary>
    public static string? Refusal(ChargeMethod method, int points, bool spansArea = true)
    {
        if (method == ChargeMethod.Equation) return null;
        string a = method == ChargeMethod.ANN ? "an" : "a";
        if (points < SurfaceMinimum)
            return $"{points} usable S point(s); {a} {method} charge needs at least {SurfaceMinimum} — the Linear equation fits from one.";
        return spansArea ? null
            : $"{points} usable S points span no area of the bias plane; {a} {method} charge needs both voltages to vary — the Linear equation fits from one.";
    }

    /// <summary>The usable S points of the document's charge data and whether they span an area, or null when there are
    /// none to count — what the window's method tooltips read (R-mc17-6).</summary>
    public static (int Points, bool SpansArea)? Usable(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data,
                                                       IntrinsicResult intrinsic)
    {
        try
        {
            var cd = Gather(doc, data, intrinsic, Settings(doc), []);
            return (cd.X.Count, cd.SpansArea);
        }
        catch (ModelingException) { return null; }
    }

    /// <summary>The sets the capacitances come from: those the settings name, or every set with intrinsic capacitances.</summary>
    internal static List<CmcDataSet> Chosen(CmcDocument doc, IntrinsicResult intrinsic, ChargeFitSettings settings) =>
        settings.DataSets.Count > 0
            ? [.. settings.DataSets.Select(n => doc.DataSets.FirstOrDefault(s => s.Name == n)
                                               ?? throw new ModelingException(n, "the charge step names it, and the document has no such data set."))]
            : doc.DataSets.Where(s => intrinsic.Sets.TryGetValue(s.Name, out var d) && d.Contains("C11")).ToList();

    /// <summary>The capacitances of the chosen sets at their intrinsic points, with each point's flatness weight. Whether
    /// there are enough for the chosen methods is the fit's question (<see cref="Require"/>).</summary>
    public static ChargeData Gather(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data, IntrinsicResult intrinsic,
                                    ChargeFitSettings settings, List<string> report)
    {
        var chosen = Chosen(doc, intrinsic, settings);
        if (chosen.Count == 0)
            throw new ModelingException(StepName, "there is no S, Y or capacitance data set to take the capacitances from.");
        // MC-10 R-mc10-5: with traps, Qd takes the trap states when pulsed S-parameters give every enabled state a level.
        var trapSettings = TrapFit.Settings(doc);
        TrapMapping? traps = null;
        if (!trapSettings.Modelled) CurrentFit.TrapCondition(chosen, StepName);
        else if (!chosen.Any(s => s.Kind == DataSetKind.PulsedSParams))
            report.Add("Qd is trap-independent: there are no pulsed S-parameters.");
        else if (trapSettings.Shifted)
            report.Add("Qd is trap-independent: the shift coupling's states reach Id alone.");
        else
        {
            traps = TrapFit.Map(doc, data, intrinsic, trapSettings, chosen, "pulsed S-parameters", requireLevels: false);
            var missing = traps.States.Where(st => traps.Levels[st].Count == 0).ToList();
            if (missing.Count > 0)
            {
                report.Add($"Qd is trap-independent: no pulsed S point gives {string.Join(", ", missing.Select(st => TrapFit.Label(trapSettings.Model, st)))} a trap level.");
                traps = null;
            }
            else
            {
                report.AddRange(traps.Report.Select(l => $"{(settings.TrappedQg ? "Qg and Qd" : "Qd")}: {l}"));
            }
        }
        var temps = CurrentFit.Temperatures(chosen, data);
        double t = temps.Count > 0 ? temps[0] : 25.0;
        bool hasT = temps.Count >= 2;
        bool modelHasT = ThermalFit.Plan(doc, data).HasTemperatureInput;
        if (!hasT && modelHasT)
            report.Add("the charges are temperature-independent: the S data is at one temperature.");
        var heating = ThermalFit.Heating(doc);
        bool ambient = settings.Temperature == ChargeTemperature.Ambient;
        // The channel's temperature is read by the charges, and by the fitted current a transit time delays.
        bool readsChannel = heating.SelfHeating && ((hasT && !ambient) || (settings.Transit is not null && modelHasT));
        var tk = new List<double>();
        var tj = new List<double>();

        int iC11 = Index("C11"), iC22 = Index("C22");
        var x = new List<(double, double)>();
        var c = new List<double>[4] { [], [], [], [] };
        var w = new List<double>();
        var phi = new List<double[]?>();
        var resistive = new List<bool>();
        bool knowsY = true;
        int poor = 0;
        foreach (var set in chosen)
        {
            if (!intrinsic.Sets.TryGetValue(set.Name, out var ds) || !ds.Contains("C11"))
                throw new ModelingException(set.Name, "the charges read its intrinsic capacitances, and it has no intrinsic S, Y or capacitance data.");
            if (DataImport.CapacitanceSource(set) is ("table" or "circuit set") and var spelling)
                report.Add($"{set.Name}: the capacitances are its {spelling}.");
            double[] f = ds["C11"].Axes[1].Values, band = ds["Band"].RealValues, flagged = ds["Flagged"].RealValues;
            double[] vgs = ds["Vgsi"].RealValues, vds = ds["Vdsi"].RealValues, ex = ds["Excluded"].RealValues;
            double[] flat = ds["Flatness"].RealValues;
            double[] igc = ds["Ig"].RealValues, idc = ds["Id"].RealValues;
            var pts = data.TryGetValue(set.Name, out var nd) && nd.Points.Count == vgs.Length ? nd.Points : null;
            double[][] cij = [ds["C11"].RealValues, ds["C12"].RealValues, ds["C21"].RealValues, ds["C22"].RealValues];
            var yv = ds.Cubes.TryGetValue("Y", out var yc) && yc.Axes.Count == 4 ? yc.ComplexValues : null;
            int ny = yv is null ? 0 : yc!.Axes[1].Values.Length;
            if (yv is null) knowsY = false;
            int nf = f.Length, nq = IntrinsicQuantities.Names.Count;
            for (int p = 0; p < vgs.Length; p++)
            {
                if (ex[p] != 0 || !double.IsFinite(vgs[p]) || !double.IsFinite(vds[p])) continue;
                var sum = new double[4];
                int count = 0;
                for (int k = 0; k < nf; k++)
                {
                    if (f[k] < band[0] || f[k] > band[1] || flagged[p * nf + k] != 0) continue;
                    for (int i = 0; i < 4; i++) sum[i] += cij[i][p * nf + k];
                    count++;
                }
                if (count == 0) continue;
                double tAmb = CurrentFit.AmbientOf(set, pts?[p]);
                // With self-heating a CW S point sits at its DC junction temperature ([X10] makes the charges functions of Tj).
                tj.Add(readsChannel && !double.IsNaN(idc[p])
                    ? tAmb + heating.RthAt(tAmb) * CurrentFit.Power(vgs[p], vds[p], double.IsNaN(igc[p]) ? 0 : igc[p], idc[p])
                    : tAmb);
                tk.Add(ambient || !hasT ? tAmb : tj[^1]);
                x.Add((vgs[p], vds[p]));
                resistive.Add(yv is not null && NetworkFit.ConductsAsResistor(yv[(p * ny * 2 + 1) * 2], yv[(p * ny * 2 + 1) * 2 + 1]));
                phi.Add(traps?.At(set.Name, p));
                for (int i = 0; i < 4; i++) c[i].Add(sum[i] / count);
                double worst = Math.Max(Finite(flat[p * nq + iC11]), Finite(flat[p * nq + iC22]));
                double weight = worst <= settings.FlatnessLimit ? 1.0 : Math.Pow(settings.FlatnessLimit / worst, 2);
                if (weight < 1) poor++;
                w.Add(weight);
            }
        }
        if (poor > 0) report.Add($"{poor} point(s) with flatness above {G(100 * settings.FlatnessLimit)} % down-weighted by (limit/flatness)².");
        if (x.Count == 0) throw new ModelingException(StepName, "0 usable S point(s): every one is excluded, or flagged across its flatness band.");
        var cd = ChargeData.Of(x, [.. c[0]], [.. c[1]], [.. c[2]], [.. c[3]], [.. w], t);
        if (knowsY && resistive.Any(r => r)) cd = cd.WithResistive([.. resistive]);
        if (settings.Transit is not null) cd = cd with { ChannelC = [.. tj] };
        if (hasT)
            cd = cd with
            {
                T = [.. tk], Ambient = ambient,
                Domain = cd.Domain with { Box = [new(ambient ? ComposedCoreProgram.Tamb : ComposedCoreProgram.T, (tk.Min(), tk.Max()))] },
            };
        return traps is null ? cd : cd with { Phi = [.. phi], Traps = traps };

        static int Index(string name) => IntrinsicQuantities.Names.ToList().IndexOf(name);
        static double Finite(double v) => double.IsFinite(v) ? v : 0;
    }

    /// <summary>The anchor: the stated one, or (0, 0); a point outside the data's hull moves to the data point nearest it.
    /// Points that span no area have no hull to be outside of, and only an equation — defined everywhere — is fitted to
    /// them, so the anchor stays where it was stated.</summary>
    internal static (double Vgs, double Vds) Anchor(ChargeData data, ChargeFitSettings settings, List<string> report)
    {
        var want = settings.Anchor ?? (0, 0);
        if (!data.SpansArea || Inside(data.Domain.Polygon, want)) return want;
        var near = data.X.MinBy(p => Math.Pow(p.Vgs - want.Vgs, 2) + Math.Pow(p.Vds - want.Vds, 2));
        report.Add($"anchor ({G(want.Vgs)}, {G(want.Vds)}) V is outside the data; charges are zero at ({G(near.Vgs)}, {G(near.Vds)}) V.");
        return near;
    }

    internal static bool Inside(IReadOnlyList<(double Vgs, double Vds)> poly, (double Vgs, double Vds) p)
    {
        int sign = 0;
        for (int k = 0; k < poly.Count; k++)
        {
            var a = poly[k]; var b = poly[(k + 1) % poly.Count];
            double cross = (b.Vgs - a.Vgs) * (p.Vds - a.Vds) - (b.Vds - a.Vds) * (p.Vgs - a.Vgs);
            int s = Math.Sign(cross);
            if (s == 0) continue;
            if (sign == 0) sign = s;
            else if (s != sign) return false;
        }
        return true;
    }

    // ── The fit ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Fits both charges (R-mc8-1 … R-mc8-4) from the open document's data and its intrinsic result.
    /// <paramref name="current"/> is the current step's result, which the drift decomposition needs. Throws
    /// <see cref="ModelingException"/> for a refusal and <see cref="OperationCanceledException"/> when cancelled.
    /// </summary>
    public static ChargeFitResult Run(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data, IntrinsicResult intrinsic,
                                      ChargeFitSettings settings, CurrentFitResult? current = null, RunControl? rc = null)
    {
        rc?.ThrowIfCancellationRequested();
        if (settings.Transit is not null && TransitRefusal(doc, settings) is { } late) throw new ModelingException(StepName, late);
        var chosen = Chosen(doc, intrinsic, settings);
        if (chosen.Count == 0) return Typed(settings);
        if (settings.Typed is not null)
            throw new ModelingException(StepName,
                $"typed capacitances and S data ({string.Join(", ", chosen.Select(c => c.Name))}) are both given; typing would discard the data. Clear the typed values to fit to it.");
        var report = new List<string>();
        return Run(Gather(doc, data, intrinsic, settings, report), settings, current, report, rc);
    }

    // ── Typed charges (MC-18) ─────────────────────────────────────────────────

    /// <summary>What the step, the export and <c>model explain</c> say of a model whose charges are all zero (R-mc18-2).</summary>
    public const string ZeroLine = "the charges are zero: S-parameters and harmonic balance see the currents alone.";

    /// <summary>Whether the document has data the charges could be fitted to — S, Y or capacitances at an intrinsic point.
    /// Without it the step writes the typed charges (R-mc18-1).</summary>
    public static bool HasData(CmcDocument doc, IntrinsicResult intrinsic) => Chosen(doc, intrinsic, Settings(doc)).Count > 0;

    /// <summary>
    /// The charges the settings type (R-mc18-1): MC-17's Linear constituents at <see cref="TypedCharges.Matrix"/>, zero at the
    /// anchor like every fitted charge. Nothing is fitted, so there are no arrays, no errors and no points.
    /// </summary>
    public static ChargeFitResult Typed(ChargeFitSettings settings)
    {
        var typed = settings.Typed ?? new TypedCharges();
        var (c11, c12, c21, c22) = typed.Matrix;
        var anchor = settings.Anchor ?? (0, 0);
        var linear = ChargeTemplates.Find(ChargeTemplates.Linear)!;
        Constituent Charge(bool gate, string k1, double v1, string k2, double v2) =>
            Constituent.Equation($"({linear.Expression(gate)})-Qanchor", Inputs,
                                 [(k1, v1), (k2, v2), ("Qanchor", v1 * anchor.Vgs + v2 * anchor.Vds)]);
        var report = new List<string> { $"no S data: the charges are typed — {typed.Text}." };
        if (settings.Transit is { } transit) report.Add($"the channel current's transit time is {transit.Text}.");
        else if (typed.IsZero) report.Add(ZeroLine);
        var record = new ChargeFitRecord
        {
            Qg = Charge(true, "C11", c11, "C12", c12), Qd = Charge(false, "C21", c21, "C22", c22), Anchor = anchor,
            Typed = typed, Transit = settings.Transit, Report = report,
        };
        return new ChargeFitResult(settings, record, new Dictionary<string, DataCube>(StringComparer.Ordinal));
    }

    /// <summary>The points a typed model's check reads its model over and drives at: the intrinsic I–V points the current
    /// step trains on, with no capacitances — there are none measured.</summary>
    internal static ChargeData TypedRegion(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data, IntrinsicResult intrinsic)
    {
        var sets = CurrentFit.ChosenIv(doc, CurrentFit.Settings(doc));
        var x = new List<(double, double)>();
        foreach (var set in sets)
        {
            if (!intrinsic.Sets.TryGetValue(set.Name, out var ds) || !ds.Contains("Vgsi")) continue;
            double[] vgs = ds["Vgsi"].RealValues, vds = ds["Vdsi"].RealValues;
            double[]? ex = ds.Contains("Excluded") ? ds["Excluded"].RealValues : null;
            for (int p = 0; p < vgs.Length; p++)
                if ((ex is null || ex[p] == 0) && double.IsFinite(vgs[p]) && double.IsFinite(vds[p])) x.Add((vgs[p], vds[p]));
        }
        if (x.Count == 0) throw new ModelingException("Check", "there is no intrinsic I–V point to read the typed charges at.");
        var zero = new double[x.Count];
        var temps = CurrentFit.Temperatures(sets, data);
        return ChargeData.Of(x, zero, zero, zero, zero, temperatureC: temps.Count > 0 ? temps[0] : 25.0);
    }

    /// <summary>Fits both charges to <paramref name="data"/> directly.</summary>
    public static ChargeFitResult Run(ChargeData data, ChargeFitSettings settings, CurrentFitResult? current = null,
                                      RunControl? rc = null) => Run(data, settings, current, [], rc);

    private static ChargeFitResult Run(ChargeData data, ChargeFitSettings settings, CurrentFitResult? current,
                                       List<string> report, RunControl? rc)
    {
        rc?.ThrowIfCancellationRequested();
        Require(data, settings);
        // The model carries the currents' trap block, so a Qd mapped under other trap settings would read the wrong lanes.
        if (data.Traps is { } mapped && current?.Record.Traps is { } fitted
            && (fitted.Model != mapped.Block.Model || !fitted.States.SequenceEqual(mapped.States)))
            throw new ModelingException(StepName,
                $"the currents were fitted with {fitted.Model} ({string.Join(", ", fitted.States)}) and the trap step now sets {mapped.Block.Model} ({string.Join(", ", mapped.States)}); fit the currents again.");
        var anchor = Anchor(data, settings, report);
        if (settings.Transit is { } transit)
        {
            data = WithoutTransit(data, transit, current ?? throw new ModelingException(StepName, NoCurrentForTransit));
            report.Add($"the channel current's transit time, {transit.Text}, is taken out of C21 and C22 before Qd is fitted.");
        }
        if (data is { HasT: true, Ambient: true } && settings.Drift is null
            && string.Join(" and ", new[] { ("Qg", settings.Qg), ("Qd", settings.Qd) }.Where(c => c.Item2.Method == ChargeMethod.ANN).Select(c => c.Item1)) is { Length: > 0 } reads)
            report.Add($"{reads}: the temperature input is the ambient, not the channel's.");
        var arrays = new Dictionary<string, DataCube>(StringComparer.Ordinal);
        var paths = new Dictionary<string, double>(StringComparer.Ordinal);
        Constituent qg, qd;
        double? cdsSpread = null;
        // T is an input of an ANN charge only; any other method is fitted temperature-independent over every point.
        ChargeData For(string what)
        {
            if (!data.HasT) return data;
            report.Add($"{what} is temperature-independent: only an ANN charge takes T; it is fitted over every temperature's points.");
            return data.Isothermal();
        }
        if (settings.Drift is { } drift)
        {
            if (current is null) throw new ModelingException(StepName, "the drift charge reads the fitted Id; fit the currents first.");
            (qg, qd, cdsSpread) = FitDrift(For("the drift charge").Untrapped(), settings, drift, current, anchor, arrays, report, rc);
        }
        else
        {
            // Only an ANN charge takes the trap states (MC-10): Qd whenever the data gives them levels, Qg when asked to.
            if (settings.TrappedQg && settings.Qg.Method != ChargeMethod.ANN)
                throw new ModelingException(StepName, $"TrappedQg needs an ANN Qg; {settings.Qg.Method} has no trap state in its form.");
            if (settings.TrappedQg && data.Phi is null)
                throw new ModelingException(StepName, "TrappedQg needs pulsed S-parameters that give every trap state a level (Traps: CaptureEmission or Custom, the Trained coupling).");
            if (data.Phi is not null && settings.Qd.Method != ChargeMethod.ANN)
                report.Add($"Qd ({settings.Qd.Method}) is trap-independent: only an ANN charge takes the trap states.");
            var qdData = settings.Qd.Method == ChargeMethod.ANN ? data : For($"Qd ({settings.Qd.Method})").Untrapped();
            qg = FitOne("Qg", true, settings.Qg, settings.Qg.Method == ChargeMethod.ANN ? settings.TrappedQg ? data : data.Untrapped() : For($"Qg ({settings.Qg.Method})").Untrapped(),
                        settings, anchor, arrays, paths, report, rc, null, out var gateNetwork);
            qd = FitOne("Qd", false, settings.Qd, qdData, settings, anchor, arrays, paths, report, rc, gateNetwork, out _);
        }

        var traps = qg.Inputs.Concat(qd.Inputs).Any(i => i.StartsWith("phi", StringComparison.Ordinal)) ? data.Traps!.Block : null;
        var program = ComposedCoreProgram.Compile(Model(qg, qd, arrays, current, data.TemperatureC, traps), "charge fit");
        if (settings.Drift is null && ChargeTemplates.IsLinear(settings.Qg.Template) && ChargeTemplates.IsLinear(settings.Qd.Template)
            && settings.Qg.Method == ChargeMethod.Equation && settings.Qd.Method == ChargeMethod.Equation)
            report.Add(CircuitSet(qg, qd));
        var errors = Errors(program, data);
        foreach (var (k, e) in errors) report.Add($"{k}: RMS error {G(100 * e.Relative)} % of its range.");
        string key = arrays.Count > 0 ? CurrentFit.ArraysKey(arrays, out _) : "";
        var record = new ChargeFitRecord
        {
            Qg = qg, Qd = qd, Arrays = key, Anchor = anchor, Errors = errors, PathDifference = paths, CdsSpread = cdsSpread,
            Traps = traps, Points = data.X.Count, Transit = settings.Transit, Report = report,
        };
        return new ChargeFitResult(settings, record, arrays);
    }

    /// <summary>
    /// <paramref name="data"/> with the delay of <paramref name="current"/>'s Id taken out of C21 and C22, as
    /// <see cref="ComposedCoreProgram.Charges"/> puts it in: what <c>Qd</c> is fitted to beside a transit time. Left in, the model
    /// would hold the delay twice. Each point is read at its channel temperature and trap states; under drain–source symmetry
    /// one at negative vds is read at its image, where the current was fitted.
    /// </summary>
    internal static ChargeData WithoutTransit(ChargeData data, ChannelTransit transit, CurrentFitResult current)
    {
        var zero = Constituent.Equation("0", Inputs);
        var program = ComposedCoreProgram.Compile(
            Model(zero, zero, new Dictionary<string, DataCube>(), current, data.TemperatureC, data.Traps?.Block, transit), "transit time");
        bool exchange = current.Settings.Symmetry == DrainSourceSymmetry.Exchange;
        double[] c21 = [.. data.C21], c22 = [.. data.C22];
        var seeds = new double[RuntimeEvaluator.MaxInputs];
        for (int k = 0; k < c21.Length; k++)
        {
            var (vgs, vds) = data.X[k];
            bool image = exchange && vds < 0;
            program.DcSeeds(image ? vgs - vds : vgs, image ? -vds : vds, data.ChannelOf(k), seeds);
            if (program.Traps is not null && data.Phi?[k] is { } own) own.CopyTo(seeds, program.TrapLane);
            var (_, _, g, d) = Capacitances(program, seeds);
            // The image's current is −Id(vgs − vds, −vds): its slopes by the chain rule.
            if (image) (g, d) = (-g, g + d);
            c21[k] -= g;
            c22[k] -= d;
        }
        return data with { C21 = c21, C22 = c22 };
    }

    private static Constituent FitOne(string name, bool gate, ChargeConstituentSettings s, ChargeData data, ChargeFitSettings settings,
                                      (double Vgs, double Vds) anchor, Dictionary<string, DataCube> arrays,
                                      Dictionary<string, double> paths, List<string> report, RunControl? rc,
                                      AnnEvaluator? gateNetwork, out AnnEvaluator? network)
    {
        rc?.ThrowIfCancellationRequested();
        network = null;
        var (c1, c2) = data.Row(gate);
        switch (s.Method)
        {
            case ChargeMethod.ANN:
            {
                // The adjoint method ([P1] §6.3.6, [X03]): ∂Q/∂vgs → Ci1 and ∂Q/∂vds → Ci2, with Q = 0 at the anchor.
                rc?.BeginStage($"Training {name}");
                var gap = data.HasT || data.Phi is not null ? Gaps.None : GapTargets(data, c1, c2);
                if (gap.X.Count > 0)
                    report.Add($"{name}: {gap.X.Count} point(s) between the measured biases held to the data's interpolant, at {G(GapWeight)} of a measured point's weight.");
                var w2 = C2Weight(c1, c2, gate ? settings.C12Floor : null);
                var (problem, inputs, domain) = data.HasT || data.Phi is not null ? AdjointExtra(data, c1, c2, anchor, w2) : (new AnnTrainingProblem(2)
                {
                    Derivatives = new AnnDerivativeData([.. data.Points, .. gap.X], [0, 1],
                                                        [.. c1.Select((v, k) => new[] { v, c2[k] }), .. gap.Targets],
                                                        [.. data.Weight.Select((w, k) => new[] { w, w * w2(c2[k]) }), .. gap.Weights.Select((w, k) => new[] { w[0], w[1] * w2(gap.Targets[k][1]) })]),
                    Anchor = new AnnAnchor([anchor.Vgs, anchor.Vds], 0),
                }, data.Inputs, data.Domain);
                var bounds = data.HasT || data.Phi is not null ? null : PhysicalBounds(data, gate, gateNetwork);
                if (!gate && data.Resistive is { } rz && rz.Count(r => r) is > 0 and var nr)
                {
                    double ceiling = data.ResistiveCdsCeiling;
                    int raised = rz.Select((r, k) => r && data.C22[k] + data.C12[k] < 0).Count(b => b);
                    int lowered = double.IsFinite(ceiling) ? rz.Select((r, k) => r && data.C22[k] + data.C12[k] > ceiling).Count(b => b) : 0;
                    report.Add($"{name}: {nr} point(s) where the channel conducts as a resistor, where no drain capacitance is measured: " +
                               $"their Cds is held between 0 and {(double.IsFinite(ceiling) ? ConservationCheck.Si(ceiling, "F") : "∞")}, the largest measured elsewhere; " +
                               $"{raised} raised to 0, {lowered} lowered to it.");
                }
                if (bounds is not null) problem = problem with { Bounds = bounds };
                var trained = AnnTrainer.Train(problem, AnnSettings(s.Hidden, s.Activation, s.MaxIterations, settings, settings.HeldOutFraction) with { FinishSteps = s.FinishSteps }, rc);
                network = trained.Network;
                foreach (string warning in trained.Warnings) report.Add($"{name}: {warning}");
                if (bounds is not null) report.Add(BoundsLine(name, gate, bounds, trained.Network, data));
                if (trained.Derivatives is { HeldOutCount: > 0 } e)
                    report.Add($"{name}: held-out ∂Q/∂v error {G(100 * e.HeldOutRelative)} % over {e.HeldOutCount} point(s).");
                foreach (var (k, v) in trained.Arrays(name)) arrays[k] = v;
                return Constituent.Ann(name, inputs, domain, s.Activation);
            }
            case ChargeMethod.Table:
                return FitTable(name, s, c1, c2, data, settings, anchor, arrays, paths, report, rc);
            default:
                return FitEquation(name, gate, s, c1, c2, data, settings, anchor, report, rc);
        }
    }

    /// <summary>
    /// The intrinsic capacitances an ANN charge may not make negative, at the measured biases and at every point of a
    /// <see cref="BoundSteps"/>² grid inside the data's hull: for Qg, Cgs = ∂Qg/∂vgs + ∂Qg/∂vds ≥ 0 and Cgd = −∂Qg/∂vds ≥ 0;
    /// for Qd, Cds = ∂Qd/∂vds + ∂Qg/∂vds ≥ 0, read from the fitted Qg (<paramref name="gateNetwork"/>; none without one).
    /// <para>No device has a negative one. Where the de-embedded data has one, the extrinsic network is wrong, and the
    /// network fit's physical term is what answers it; here the bound keeps the charge from inventing one between the
    /// measured biases, where the fit matched non-conservative C21 and C22 by dipping (a dense family: −31 fF of Cds near
    /// the knee, where every measured Cds was positive).</para>
    /// </summary>
    private static AnnBoundData? PhysicalBounds(ChargeData data, bool gate, AnnEvaluator? gateNetwork)
    {
        if (!gate && gateNetwork is null) return null;
        var x = new List<double[]>(data.Points);
        if (data.SpansArea)
        {
            double gLo = data.X.Min(p => p.Vgs), gHi = data.X.Max(p => p.Vgs), dLo = data.X.Min(p => p.Vds), dHi = data.X.Max(p => p.Vds);
            for (int i = 0; i <= BoundSteps; i++)
            for (int j = 0; j <= BoundSteps; j++)
            {
                var v = (Vgs: gLo + (gHi - gLo) * i / BoundSteps, Vds: dLo + (dHi - dLo) * j / BoundSteps);
                if (Inside(data.Domain.Polygon, v)) x.Add([v.Vgs, v.Vds]);
            }
        }
        if (gate) return new AnnBoundData(x, [0, 1], [[1, 1], [0, -1]], [.. x.Select(_ => new[] { 0.0, 0.0 })]);
        var grad = new double[2];
        var lower = x.Select(p => { gateNetwork!.Evaluate(p, grad); return new[] { -grad[1] }; }).ToArray();
        return new AnnBoundData(x, [0, 1], [[0, 1]], lower);
    }

    /// <summary>What the bounds held: where they were asked, and any the trained charge still crosses.</summary>
    private static string BoundsLine(string name, bool gate, AnnBoundData bounds, AnnEvaluator network, ChargeData data)
    {
        string[] names = gate ? ["Cgs", "Cgd"] : ["Cds"];
        var grad = new double[2];
        var worst = new double[names.Length];
        var at = new double[names.Length][];
        var count = new int[names.Length];
        for (int k = 0; k < bounds.X.Count; k++)
        {
            network.Evaluate(bounds.X[k], grad);
            for (int b = 0; b < names.Length; b++)
            {
                double c = bounds.Coefficients[b][0] * grad[0] + bounds.Coefficients[b][1] * grad[1] - bounds.Lower[k][b];
                if (c < 0) { count[b]++; if (c < worst[b]) { worst[b] = c; at[b] = bounds.X[k]; } }
            }
        }
        // A shortfall below a thousandth of the capacitances' scale is the penalty's own boundary, not a negative capacitance.
        double scale = 1e-3 * data.C11.Concat(data.C22).Max(Math.Abs);
        var crossed = Enumerable.Range(0, names.Length).Where(b => worst[b] < -scale)
            .Select(b => $"{names[b]} still negative at {count[b]} of them, down to {G(worst[b] * 1e15)} fF at Vgs {G(at[b][0])} V, Vds {G(at[b][1])} V").ToList();
        return $"{name}: {string.Join(" and ", names)} held at or above 0 at {bounds.X.Count} point(s), the measured biases and a grid inside their hull"
               + (crossed.Count == 0 ? "." : $"; {string.Join("; ", crossed)}.");
    }

    /// <summary>
    /// The grid the capacitance bounds are held on: this many steps along each axis of the data's span. The bound holds
    /// only where it is asked; on a 24-step grid a process's Qd still dipped to −37 fF between grid points beside the
    /// resistive region (low Vds, channel on), and 48 steps left −1.7 fF, at about three times the training time.
    /// </summary>
    internal const int BoundSteps = 48;

    /// <summary>How much a gap point weighs, as a fraction of the measured points' mean weight.</summary>
    internal const double GapWeight = 0.3;

    /// <summary>The grid the gap points are taken from: this many steps along each axis of the data's span.</summary>
    internal const int GapSteps = 24;

    /// <summary>A grid point closer to a measured bias than this fraction of the data's spacing is not a gap.</summary>
    internal const double GapExclusion = 0.5;

    /// <summary>
    /// The data has gaps when some point of its hull is farther than this many spacings from every measured bias. S on a
    /// few drain voltages has holes of 2.5 spacings; a dense bias grid has none past 0.8, and on such data the gap points
    /// conflicted with steep measured capacitances near Vds = 0 (C21 6.6 % → 44.5 % on one kit family) instead of helping.
    /// </summary>
    internal const double GapPresence = 1.5;

    private sealed record Gaps(List<double[]> X, List<double[]> Targets, List<double[]> Weights)
    {
        public static Gaps None => new([], [], []);
    }

    /// <summary>
    /// The derivative targets for the gaps in the data. When the data has gaps (<see cref="GapPresence"/>), the points of
    /// a <see cref="GapSteps"/>² grid over the data's span that lie inside its hull and farther than
    /// <see cref="GapExclusion"/> of the data's spacing (the median nearest-neighbour distance, each axis scaled to its
    /// span) from every measured bias. Each holds ∂Q/∂vgs and ∂Q/∂vds
    /// to the measured capacitances' radial-basis interpolant at <see cref="GapWeight"/> of a measured point's weight.
    /// <para>The adjoint fit constrains a charge's derivatives only at the measured biases. On S measured at a few drain
    /// voltages the network is free between them, and where the measured C21 and C22 are not the derivatives of one charge
    /// it matches both on the lines by swinging between them: tens of fF of Cds, and Cm, where the data is flat. Measured
    /// over five devices and six seeds (src/Design/RESOLVED.md, 2026-12-07): on three Vds lines the swing fell by one to
    /// two orders and every seed gave the same fit, where without the gap points the error moved several-fold with the
    /// seed. Dense data has no gaps and is fitted exactly as before. More restarts did not help.</para>
    /// <para>None for fewer than three points, data spanning no area, or more points than the RBF takes; and not asked for
    /// a charge that also takes T or trap states, whose gaps lie in more than the bias plane.</para>
    /// </summary>
    private static Gaps GapTargets(ChargeData data, double[] c1, double[] c2)
    {
        int n = data.X.Count;
        if (n < 3 || n > Regrid.RbfPointLimit || !data.SpansArea) return Gaps.None;
        double gLo = data.X.Min(p => p.Vgs), gHi = data.X.Max(p => p.Vgs), dLo = data.X.Min(p => p.Vds), dHi = data.X.Max(p => p.Vds);
        if (!(gHi > gLo) || !(dHi > dLo)) return Gaps.None;
        var u = data.X.Select(p => ((p.Vgs - gLo) / (gHi - gLo), (p.Vds - dLo) / (dHi - dLo))).ToArray();
        double Nearest((double, double) q, int skip)
        {
            double best = double.MaxValue;
            for (int k = 0; k < u.Length; k++)
                if (k != skip) best = Math.Min(best, Math.Pow(u[k].Item1 - q.Item1, 2) + Math.Pow(u[k].Item2 - q.Item2, 2));
            return Math.Sqrt(best);
        }
        var spacing = Enumerable.Range(0, n).Select(k => Nearest(u[k], k)).Where(d => d > 0).Order().ToArray();
        if (spacing.Length == 0) return Gaps.None;
        double h = spacing[spacing.Length / 2];
        var grid = new List<((double, double) Q, (double Vgs, double Vds) V, double Distance)>();
        for (int i = 0; i <= GapSteps; i++)
        for (int j = 0; j <= GapSteps; j++)
        {
            (double, double) q = ((double)i / GapSteps, (double)j / GapSteps);
            var v = (Vgs: gLo + q.Item1 * (gHi - gLo), Vds: dLo + q.Item2 * (dHi - dLo));
            if (Inside(data.Domain.Polygon, v)) grid.Add((q, v, Nearest(q, -1)));
        }
        if (grid.Count == 0 || grid.Max(g => g.Distance) <= GapPresence * h) return Gaps.None;
        var gaps = Gaps.None;
        Func<double, double, double>? f1 = null, f2 = null;
        double w = GapWeight * data.Weight.Average();
        foreach (var (_, v, distance) in grid)
        {
            if (distance <= GapExclusion * h) continue;
            f1 ??= Regrid.Rbf(data.X, c1);
            f2 ??= Regrid.Rbf(data.X, c2);
            gaps.X.Add([v.Vgs, v.Vds]);
            gaps.Targets.Add([f1(v.Vgs, v.Vds), f2(v.Vgs, v.Vds)]);
            gaps.Weights.Add([w, w]);
        }
        return gaps;
    }

    /// <summary>
    /// What <see cref="ChargeFitSettings.C12Floor"/> multiplies a point's ∂Q/∂vds weight by. The trainer counts both
    /// capacitances in farads; with a floor, a relative error in C12 counts as <see cref="C12Share"/> of the same relative
    /// error in C11 does. 1 everywhere without a floor.
    /// </summary>
    internal static Func<double, double> C2Weight(double[] c1, double[] c2, double? floor)
    {
        double most = c2.Where(double.IsFinite).Select(Math.Abs).DefaultIfEmpty(0).Max();
        double c1Rms = Math.Sqrt(c1.Where(double.IsFinite).Select(c => c * c).DefaultIfEmpty(0).Average());
        if (floor is not { } f || !(most > 0) || !(c1Rms > 0)) return _ => 1.0;
        return c => { double r = C12Share * c1Rms / Math.Max(Math.Abs(c), f * most); return r * r; };
    }

    /// <summary>One charge cannot always follow both capacitances, and C11 sets the input reactance: at equal shares it gives
    /// up several times what it does here for little more of C12.</summary>
    internal const double C12Share = 0.3;

    /// <summary>
    /// The adjoint problem with inputs beyond the voltages: T (MC-9) and, for a trapped <c>Qd</c>, the trap states (MC-10;
    /// a pulsed point beyond its trap-setting bias is left out). The capacitances constrain ∂Q/∂v at each point's own
    /// temperature and trap state; the charge's zero is fixed at the anchor bias for EVERY value of each further input, by
    /// ∂Q/∂x = 0 at nine values along it (the others at their middles) and the value 0 at the middle — a charge that moved
    /// with T or a trap state at the anchor would carry a displacement current the data never measured. Returns the
    /// problem, its inputs, and the domain with each further input's interval in its box.
    /// </summary>
    private static (AnnTrainingProblem Problem, IReadOnlyList<string> Inputs, TrainingDomain Domain) AdjointExtra(
        ChargeData data, double[] c1, double[] c2, (double Vgs, double Vds) anchor, Func<double, double> w2)
    {
        var states = data.Phi is null ? [] : data.Traps!.States;
        IReadOnlyList<string> inputs = [.. data.Inputs, .. states];
        int d = inputs.Count;
        var x = new List<double[]>();
        var targets = new List<double[]>();
        var weights = new List<double[]>();
        var points = data.PointsWithT;
        for (int k = 0; k < data.X.Count; k++)
        {
            if (data.Phi is not null && data.Phi[k] is null) continue;
            var p = points[k];
            x.Add([.. p, .. data.Phi?[k] ?? []]);
            targets.Add([c1[k], c2[k], .. new double[d - 2]]);
            weights.Add([data.Weight[k], data.Weight[k] * w2(c2[k]), .. new double[d - 2]]);
        }
        var box = new List<KeyValuePair<string, (double Lo, double Hi)>>();
        var mid = new double[d];
        for (int j = 2; j < d; j++)
        {
            double lo = x.Min(p => p[j]), hi = x.Max(p => p[j]);
            if (!(hi > lo)) (lo, hi) = (lo - 0.5, hi + 0.5);
            box.Add(new(inputs[j], (lo, hi)));
            mid[j] = 0.5 * (lo + hi);
        }
        double mean = weights.Average(w => w[0]);
        for (int j = 2; j < d; j++)
        {
            var (lo, hi) = box[j - 2].Value;
            for (int k = 0; k <= 8; k++)
            {
                var p = (double[])mid.Clone();
                (p[0], p[1], p[j]) = (anchor.Vgs, anchor.Vds, lo + (hi - lo) * k / 8.0);
                x.Add(p);
                targets.Add(new double[d]);
                var w = new double[d];
                w[j] = mean;
                weights.Add(w);
            }
        }
        var at = (double[])mid.Clone();
        (at[0], at[1]) = (anchor.Vgs, anchor.Vds);
        var problem = new AnnTrainingProblem(d)
        {
            Derivatives = new AnnDerivativeData(x, [.. Enumerable.Range(0, d)], targets, weights),
            Anchor = new AnnAnchor(at, 0),
        };
        return (problem, inputs, data.Domain with { Box = box });
    }

    /// <summary>The trainer's settings. Parallel: its blocks are summed in a fixed order, so the weights are the serial ones.</summary>
    private static AnnTrainingSettings AnnSettings(IReadOnlyList<int> hidden, AnnActivation activation, int iterations,
                                                   ChargeFitSettings s, double heldOut) =>
        new() { Hidden = hidden, Activation = activation, MaxIterations = iterations, Restarts = s.Restarts, Seed = s.Seed,
                HeldOutFraction = heldOut, Parallel = true };

    /// <summary>
    /// [P1] eqs. 6.30/6.31: each capacitance interpolated over the scattered points, both paths integrated onto the hull's
    /// bounding grid, the chosen one (or their mean) kept as an MC-2 table. The paths' difference is recorded.
    /// </summary>
    private static Constituent FitTable(string name, ChargeConstituentSettings s, double[] c1, double[] c2, ChargeData data,
                                        ChargeFitSettings settings, (double Vgs, double Vds) anchor,
                                        Dictionary<string, DataCube> arrays, Dictionary<string, double> paths,
                                        List<string> report, RunControl? rc)
    {
        rc?.BeginStage($"Interpolating {name}");
        Func<double, double, double> f1, f2;
        double[] vgs, vds;
        double step = s.GridStep;
        // Capacitances already on a complete vgs × vds grid are splined through their own samples and integrated on that
        // grid (MC-30 D1); a grid with holes, or scattered points, goes through the chosen interpolant as before.
        var grid = DataGrid.Detect([.. data.X.Select(p => new[] { p.Vgs, p.Vds })]);
        if (grid is { Complete: true })
        {
            (vgs, vds) = (grid.Sites[0], grid.Sites[1]);
            f1 = OnGrid(grid, c1);
            f2 = OnGrid(grid, c2);
            step = Math.Max(vgs.Zip(vgs.Skip(1), (p, q) => q - p).Max(), vds.Zip(vds.Skip(1), (p, q) => q - p).Max());
            report.Add($"{name}: Table on the data's own {grid.Shape} grid.");
        }
        else
        {
            if (grid is not null) report.Add(grid.HolesSentence(name, Inputs));
            f1 = Interpolant(c1, s.Interpolant, data, AnnSettings(s.Hidden, s.Activation, s.MaxIterations, settings, 0.0), rc);
            f2 = Interpolant(c2, s.Interpolant, data, AnnSettings(s.Hidden, s.Activation, s.MaxIterations, settings, 0.0), rc);
            var poly = data.Domain.Polygon;
            vgs = Regrid.Axis(poly.Min(p => p.Vgs), poly.Max(p => p.Vgs), s.GridStep);
            vds = Regrid.Axis(poly.Min(p => p.Vds), poly.Max(p => p.Vds), s.GridStep);
        }
        double typical = Math.Sqrt(c1.Concat(c2).Average(v => v * v));
        rc?.BeginStage($"Integrating {name}", vgs.Length + vds.Length, "line(s)");
        var (a, b) = LineIntegral.OntoGrid(f1, f2, anchor, vgs, vds, 1e-7 * typical * step, rc);

        double[] values = s.Path switch
        {
            IntegrationPath.A => a,
            IntegrationPath.B => b,
            _ => [.. a.Select((v, k) => 0.5 * (v + b[k]))],
        };
        double range = values.Max() - values.Min();
        double diff = range > 0 ? Math.Sqrt(a.Select((v, k) => (v - b[k]) * (v - b[k])).Average()) / range : 0;
        paths[name] = diff;
        report.Add($"{name}: paths A and B differ by {G(100 * diff)} % of its range.");

        IReadOnlyList<double[]> sites = [vgs, vds];
        var coefficients = TensorSplineFit.Fit(sites, values, s.Smoothing);
        foreach (var (k, v) in ComposedArrays.Table(name, Inputs, sites, values, coefficients)) arrays[k] = v;
        return Constituent.Table(name, Inputs, data.Domain, s.Smoothing);
    }

    /// <summary>One capacitance as an interpolating tensor spline through its own samples on the data's grid — exact at the
    /// samples; the charge table's own smoothing applies once, to the charges.</summary>
    private static Func<double, double, double> OnGrid(DataGrid grid, double[] c)
    {
        var values = new double[grid.Sites[0].Length * grid.Sites[1].Length];
        for (int k = 0; k < c.Length; k++) values[grid.Flat[k]] = c[k];
        var table = new TableEvaluator(grid.Sites, TensorSplineFit.Fit(grid.Sites, values));
        return (vgs, vds) =>
        {
            Span<double> g = stackalloc double[2];
            return table.Evaluate([vgs, vds], g);
        };
    }

    /// <summary>A smooth function of one capacitance over the scattered points: a radial-basis interpolant through them, or a
    /// network trained on them and continued linearly outside the hull.</summary>
    internal static Func<double, double, double> Interpolant(double[] c, RegridSource source, ChargeData data,
                                                             AnnTrainingSettings ann, RunControl? rc)
    {
        if (source == RegridSource.RBF) return Regrid.RbfWithinLimit(data.X, c, rc);
        var trained = AnnTrainer.Train(new AnnTrainingProblem(2) { Values = new AnnValueData(data.Points, c, data.Weight) }, ann, rc);
        // Two inputs, so the domain's polygon alone: data at two or more temperatures carries a T box the network has no input for.
        var linear = new GuidedExtrapolation(trained.Network, data.Domain with { Box = [] }, Inputs, 0.0, null);
        return (vgs, vds) =>
        {
            Span<double> p = [vgs, vds];
            Span<double> g = stackalloc double[2];
            return linear.Evaluate(p, g);
        };
    }

    /// <summary>A template or the user's expression fitted to the row's two capacitances — its partial derivatives — then
    /// shifted by a constant <c>Qanchor</c> so it is zero at the anchor.</summary>
    private static Constituent FitEquation(string name, bool gate, ChargeConstituentSettings s, double[] c1, double[] c2,
                                           ChargeData data, ChargeFitSettings settings, (double Vgs, double Vds) anchor,
                                           List<string> report, RunControl? rc)
    {
        string expression;
        IReadOnlyList<TemplateParameter> parameters;
        if (s.Template is { } t)
        {
            var tpl = ChargeTemplates.Find(t)
                ?? throw new ModelingException(name, $"'{t}' is not a template here; the templates are {string.Join(", ", ChargeTemplates.Names)}.");
            expression = tpl.Expression(gate);
            parameters = tpl.Parameters(gate, new ChargeTemplateData([.. data.X.Select(p => p.Vgs)], [.. data.X.Select(p => p.Vds)], c1, c2));
        }
        else
        {
            expression = s.Expression ?? throw new ModelingException(name, $"a {name} equation names a template or an Expression.");
            parameters = [];
        }
        parameters = CurrentFit.Overrides(name, parameters, s.Parameters);
        // R-mc17-2: each point gives the charge two targets, its two capacitances.
        int free = parameters.Count(p => !p.Lock), targets = 2 * data.X.Count;
        if (targets < free)
            throw new ModelingException(name,
                $"{data.X.Count} usable S point(s) give {name} {targets} target(s), and its equation has {free} free parameter(s) — the Linear equation fits from one.");

        var x = data.Points;
        rc?.BeginStage($"Fitting {name}", 0, "evaluation(s)");
        var fit = EquationFit.Fit([new EquationTerm(expression, x, c1, data.Weight, 0), new EquationTerm(expression, x, c2, data.Weight, 1)],
                                  parameters, s.Algorithm, settings.Seed, name, rc);
        double q0 = EquationFit.Function(expression, fit.Values, name)(anchor.Vgs, anchor.Vds).F;
        if (ChargeTemplates.IsLinear(s.Template)) report.Add(LinearLine(name, fit.Values, c1, c2));
        return Constituent.Equation($"({expression})-Qanchor", Inputs,
                                    [.. fit.Values.Select(kv => (kv.Key, kv.Value)), ("Qanchor", q0)]);
    }

    /// <summary>A linear charge's report line (R-mc17-2): <c>Qg: Linear from 2 bias point(s) — C11 120 fF ± 3 fF, C12 −20 fF ± 0.5 fF</c>,
    /// each value with the RMS of the points about it — what a constant matrix cannot follow — once there is more than one.</summary>
    private static string LinearLine(string name, IReadOnlyList<KeyValuePair<string, double>> values, double[] c1, double[] c2)
    {
        string Value(int k, double[] measured)
        {
            var (key, v) = (values[k].Key, values[k].Value);
            string text = $"{key} {ConservationCheck.Si(v, "F")}";
            return measured.Length < 2 ? text : $"{text} ± {ConservationCheck.Si(Math.Sqrt(measured.Average(m => (m - v) * (m - v))), "F")}";
        }
        return $"{name}: Linear from {c1.Length} bias point(s) — {Value(0, c1)}, {Value(1, c2)}.";
    }

    /// <summary>The circuit set of two linear charges (R-mc17-1), in <see cref="IntrinsicQuantities"/>' convention:
    /// <c>Cgs = C11 + C12</c>, <c>Cgd = −C12</c>, <c>Cds = C22 + C12</c>, <c>Cm = C21 − C12</c>.</summary>
    private static string CircuitSet(Constituent qg, Constituent qd)
    {
        double P(Constituent c, string key) => c.Parameters.First(kv => kv.Key == key).Value;
        double c11 = P(qg, "C11"), c12 = P(qg, "C12"), c21 = P(qd, "C21"), c22 = P(qd, "C22");
        return $"Cgs {ConservationCheck.Si(c11 + c12, "F")}, Cgd {ConservationCheck.Si(-c12, "F")}, " +
               $"Cds {ConservationCheck.Si(c22 + c12, "F")}, Cm {ConservationCheck.Si(c21 - c12, "F")}.";
    }

    /// <summary>
    /// What the <c>.cmodel</c>'s provenance and <c>model explain</c> say of linear charges (R-mc17-5):
    /// <c>Qg, Qd: Linear from 1 bias point(s)</c> — or the one charge that is — so such a model is never mistaken for a
    /// nonlinear one; typed charges (R-mc18-4): <c>Qg, Qd: typed (Cgs 300 fF, Cgd 50 fF, Cds 80 fF, Cm 0 F)</c>. Null when
    /// neither charge is linear.
    /// </summary>
    public static string? LinearProvenance(ChargeFitSettings settings, ChargeFitRecord record)
    {
        // R-mc18-4: typed charges say so, with the values typed.
        if (record.Typed is { } typed) return $"Qg, Qd: typed ({typed.Text})";
        if (settings.Drift is not null) return null;
        var linear = new[] { ("Qg", settings.Qg), ("Qd", settings.Qd) }
            .Where(c => c.Item2.Method == ChargeMethod.Equation && ChargeTemplates.IsLinear(c.Item2.Template))
            .Select(c => c.Item1).ToList();
        return linear.Count == 0 ? null : $"{string.Join(", ", linear)}: Linear from {record.Points} bias point(s)";
    }

    // ── The drift decomposition (R-mc8-3) ─────────────────────────────────────

    private static (Constituent Qg, Constituent Qd, double CdsSpread) FitDrift(
        ChargeData data, ChargeFitSettings settings, DriftChargeSettings drift, CurrentFitResult current,
        (double Vgs, double Vds) anchor, Dictionary<string, DataCube> arrays, List<string> report, RunControl? rc)
    {
        var channel = Channel(current, data.TemperatureC);
        int n = data.X.Count;
        var zero = Enumerable.Range(0, n).Where(k => Math.Abs(data.X[k].Vds) <= drift.VdsZero).ToArray();
        if (zero.Length < 3)
            throw new ModelingException(StepName,
                $"{zero.Length} point(s) at |vds| ≤ {G(drift.VdsZero)} V; the depletion charges are fitted there and need at least 3.");
        var ann = AnnSettings(drift.Hidden, AnnActivation.Tanh, drift.MaxIterations, settings, 0.0);
        var box = new Dictionary<string, (double, double)>(StringComparer.Ordinal);

        // The depletion charges at vds = 0 ([I11] §III, [P1] eq. 6.43): QGS(vgs) on Cgs = C11 + C12, QGD(vgd) on Cgd = −C12.
        var qgs = Train1D(DriftCharges.Qgs, [.. zero.Select(k => data.X[k].Vgs)], [.. zero.Select(k => data.C11[k] + data.C12[k])],
                          [.. zero.Select(k => data.Weight[k])], anchor.Vgs, ann, arrays, box, report, rc);
        var qgd = Train1D(DriftCharges.Qgd, [.. zero.Select(k => data.X[k].Vgs - data.X[k].Vds)], [.. zero.Select(k => -data.C12[k])],
                          [.. zero.Select(k => data.Weight[k])], anchor.Vgs - anchor.Vds, ann, arrays, box, report, rc);

        // The drift charge on what the depletion charges leave ([I11] eq. 4). With R1 = C11 − QGS' − QGD' and
        // R2 = C12 + QGD', the decomposition says R1 = ∂Qdr/∂vgd + τ·gm and R2 = −∂Qdr/∂vgd + τ·gds, so exactly
        // τ = (R1 + R2)/(gm + gds) and ∂Qdr/∂vgd = (R1·gds − R2·gm)/(gm + gds). A point weighs (gm + gds)² relative to
        // the largest — the conditioning of that solve — and Qdrift = 0 along Id = 0 is imposed as values.
        var vgd = new double[n]; var id = new double[n]; var gm = new double[n]; var gds = new double[n];
        for (int k = 0; k < n; k++)
        {
            vgd[k] = data.X[k].Vgs - data.X[k].Vds;
            (id[k], gm[k], gds[k]) = channel(data.X[k].Vgs, data.X[k].Vds);
        }
        double denMax = Enumerable.Range(0, n).Max(k => Math.Abs(gm[k] + gds[k]));
        if (!(denMax > 0)) throw new ModelingException(StepName, "the fitted Id has no conductance over the data; the drift charge needs one.");
        var dx = new List<double[]>(); var dt = new List<double[]>(); var dw = new List<double[]>();
        for (int k = 0; k < n; k++)
        {
            double den = gm[k] + gds[k];
            double ww = data.Weight[k] * Math.Pow(den / denMax, 2);
            if (!(ww > 1e-12)) continue;
            double r1 = data.C11[k] - Slope(qgs, data.X[k].Vgs) - Slope(qgd, vgd[k]);
            double r2 = data.C12[k] + Slope(qgd, vgd[k]);
            dx.Add([vgd[k], id[k]]);
            dt.Add([(r1 * gds[k] - r2 * gm[k]) / den, (r1 + r2) / den]);
            dw.Add([ww, ww]);
        }
        if (dx.Count < 4) throw new ModelingException(StepName, $"{dx.Count} point(s) carry current; the drift charge needs at least 4.");
        double vgdLo = vgd.Min(), vgdHi = vgd.Max(), idLo = Math.Min(0, id.Min()), idHi = Math.Max(0, id.Max());
        double[][] line = [.. Enumerable.Range(0, 21).Select(j => new[] { vgdLo + (vgdHi - vgdLo) * j / 20.0, 0.0 })];
        rc?.BeginStage("Training Qdrift");
        var qdr = AnnTrainer.Train(new AnnTrainingProblem(2)
        {
            Values = new AnnValueData(line, new double[line.Length]),
            Derivatives = new AnnDerivativeData(dx, [0, 1], dt, dw),
        }, ann, rc);
        foreach (string w in qdr.Warnings) report.Add($"Qdrift: {w}");
        foreach (var (k, v) in qdr.Arrays(DriftCharges.Qdrift)) arrays[k] = v;
        box[DriftCharges.DriftVgd] = (vgdLo, vgdHi);
        box[DriftCharges.DriftId] = (idLo, idHi);

        // QDS(vds) on Cds = C22 + C12 = QDS' + λ·∂Qdr/∂vds at every point — a 1-D fit, so the spread of Cds across vgs at a
        // fixed vds is what it cannot represent.
        var cds = new double[n];
        Span<double> g = stackalloc double[2];
        for (int k = 0; k < n; k++)
        {
            qdr.Network.Evaluate([vgd[k], id[k]], g);
            cds[k] = data.C22[k] + data.C12[k] - drift.Lambda * (-g[0] + g[1] * gds[k]);
        }
        var qds = Train1D(DriftCharges.Qds, [.. data.X.Select(p => p.Vds)], cds, data.Weight, anchor.Vds, ann, arrays, box, report, rc);
        double miss = 0, size = 0;
        for (int k = 0; k < n; k++)
        {
            miss += Math.Pow(Slope(qds, data.X[k].Vds) - cds[k], 2);
            size += cds[k] * cds[k];
        }
        double spread = size > 0 ? Math.Sqrt(miss / size) : 0;
        report.Add($"Cds varies {G(100 * spread)} % across vgs at fixed vds; QDS(vds) cannot follow that.");

        var domain = new TrainingDomain(data.Domain.Polygon,
            [.. DriftCharges.BoxKeys.Select(k => new KeyValuePair<string, (double Lo, double Hi)>(k, box[k]))]);
        return (Constituent.Drift(true, domain), Constituent.Drift(false, domain, drift.Lambda), spread);
    }

    /// <summary>A 1-D charge piece by adjoint training on its capacitance, zero at <paramref name="zeroAt"/>.</summary>
    private static AnnTrainingResult Train1D(string name, double[] v, double[] c, double[] w, double zeroAt, AnnTrainingSettings ann,
                                             Dictionary<string, DataCube> arrays, Dictionary<string, (double, double)> box,
                                             List<string> report, RunControl? rc)
    {
        double lo = v.Min(), hi = v.Max();
        if (!(hi > lo)) throw new ModelingException(StepName, $"{name}'s points do not vary; a 1-D charge needs a range.");
        rc?.BeginStage($"Training {name}");
        var trained = AnnTrainer.Train(new AnnTrainingProblem(1)
        {
            Derivatives = new AnnDerivativeData([.. v.Select(x => new[] { x })], [0], [.. c.Select(y => new[] { y })],
                                                [.. w.Select(x => new[] { x })]),
            Anchor = new AnnAnchor([zeroAt], 0),
        }, ann, rc);
        foreach (string warning in trained.Warnings) report.Add($"{name}: {warning}");
        foreach (var (k, a) in trained.Arrays(name)) arrays[k] = a;
        box[name] = (lo, hi);
        return trained;
    }

    private static double Slope(AnnTrainingResult piece, double v)
    {
        Span<double> g = stackalloc double[1];
        piece.Network.Evaluate([v], g);
        return g[0];
    }

    /// <summary>The fitted channel current as the core evaluates it — <c>IdRF</c> when dispersive — with <c>gm</c>, <c>gds</c>.</summary>
    internal static Func<double, double, (double Id, double Gm, double Gds)> Channel(CurrentFitResult current, double temperatureC)
    {
        var zero = Constituent.Equation("0", Inputs);
        var program = ComposedCoreProgram.Compile(Model(zero, zero, new Dictionary<string, DataCube>(), current, temperatureC), "current fit");
        return (vgs, vds) =>
        {
            // At a DC operating point: T at the temperature given, every trap state at its DC value.
            Span<double> s = stackalloc double[RuntimeEvaluator.MaxInputs];
            Span<double> g = stackalloc double[RuntimeEvaluator.MaxInputs];
            program.DcSeeds(vgs, vds, temperatureC, s);
            double id = program.Channel(s[..program.Width], g);
            return (id, g[0], g[1]);
        };
    }

    // ── The model and the report (R-mc8-4) ────────────────────────────────────

    /// <summary>
    /// A model holding these charges and, when given, the fitted currents (equations of zero otherwise), inside
    /// <see cref="IntrinsicNetwork"/> at one finger — what the conservation checks run.
    /// </summary>
    internal static ComposedModel Model(Constituent qg, Constituent qd, IReadOnlyDictionary<string, DataCube> chargeArrays,
                                        CurrentFitResult? current, double temperatureC, ModelTraps? traps = null,
                                        ChannelTransit? transit = null)
    {
        var all = new Dictionary<string, DataCube>(chargeArrays, StringComparer.Ordinal);
        var zero = Constituent.Equation("0", Inputs);
        Constituent id = zero, ig = Constituent.GateEquations("0", "0", Inputs);
        Constituent? idRf = null;
        ModelExtrapolation? extrapolation = null;
        ModelDispersion? dispersion = null;
        if (current is not null)
        {
            var r = current.Record;
            (id, ig, idRf) = (r.Id, r.Ig, r.IdRF);
            foreach (var (k, v) in current.Arrays) all[k] = v;
            extrapolation = r.Gx.Count > 0 ? new ModelExtrapolation(r.Gx) { Mode = current.Settings.Extrapolation } : null;
            dispersion = r.Tau is { } tau ? new ModelDispersion(tau) : null;
        }
        return new ComposedModel
        {
            BasePeriphery = new BasePeriphery(1, "1 um"),
            Temperature = TemperatureOf([id, ig, qg, qd, idRf], temperatureC),
            Network = new ExtrinsicNetwork(IntrinsicNetwork, []),
            Core = new CoreConstituents(id, ig, qg, qd, idRf)
            {
                Dispersion = dispersion, TransitTime = transit?.Time ?? 0, TransitResistance = transit?.Resistance ?? 0,
                TransitResistanceSlope = transit?.ResistanceSlope ?? 0,
            },
            Traps = current?.Record.Traps ?? traps,
            Extrapolation = extrapolation,
            Arrays = all,
        };
    }

    /// <summary>
    /// <c>Single</c> at <paramref name="t0"/> when no constituent reads T; otherwise <c>Range</c> over every training
    /// interval of T — or, when only equations read it, a range wide enough never to clamp.
    /// </summary>
    /// <summary>Whether a constituent takes a temperature, the channel's or the ambient.</summary>
    internal static bool ReadsTemperature(Constituent c) => c.Inputs.Contains(ComposedCoreProgram.T) || c.Inputs.Contains(ComposedCoreProgram.Tamb);

    internal static ModelTemperature TemperatureOf(IEnumerable<Constituent?> constituents, double t0)
    {
        var withT = constituents.Where(c => c is not null && ReadsTemperature(c)).ToList();
        if (withT.Count == 0) return ModelTemperature.Single(t0);
        double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
        foreach (var c in withT)
            foreach (var b in c!.Domain?.Box.Where(b => b.Key is ComposedCoreProgram.T or ComposedCoreProgram.Tamb) ?? [])
                (lo, hi) = (Math.Min(lo, b.Value.Lo), Math.Max(hi, b.Value.Hi));
        return lo < hi ? ModelTemperature.Range(lo, hi) : ModelTemperature.Range(-273.15, 1000);
    }

    /// <summary>A fitted step's model, as <see cref="Model(Constituent, Constituent, IReadOnlyDictionary{string, DataCube}, CurrentFitResult?, double)"/>.</summary>
    public static ComposedModel Model(ChargeFitResult charges, CurrentFitResult? current, double temperatureC = 25) =>
        Model(charges.Record.Qg, charges.Record.Qd, charges.Arrays, current, temperatureC, charges.Record.Traps, charges.Record.Transit);

    /// <summary>The capacitance matrix of a model's charges at a point: <c>(C11, C12, C21, C22)</c>.</summary>
    public static (double C11, double C12, double C21, double C22) Capacitances(ComposedCoreProgram program, double vgs, double vds,
                                                                                double temperatureC = 25)
    {
        Span<double> s = stackalloc double[RuntimeEvaluator.MaxInputs];
        program.DcSeeds(vgs, vds, temperatureC, s);
        return Capacitances(program, s);
    }

    /// <summary>The capacitance matrix at explicit seeds (a pulsed point's own trap states, MC-10).</summary>
    internal static (double C11, double C12, double C21, double C22) Capacitances(ComposedCoreProgram program, ReadOnlySpan<double> seeds)
    {
        Span<double> gg = stackalloc double[RuntimeEvaluator.MaxInputs], gd = stackalloc double[RuntimeEvaluator.MaxInputs];
        program.Charges(seeds[..program.Width], gg, gd);
        return (gg[0], gg[1], gd[0], gd[1]);
    }

    internal static Dictionary<string, CapacitanceErrorRecord> Errors(ComposedCoreProgram program, ChargeData data)
    {
        // The drain row is judged where Qd was fitted: not where the channel conducts as a resistor (ChargeData.Resistive).
        double[][] measured = [data.C11, data.C12, data.C21, data.C22];
        bool Counts(int i, int k) => i < 2 || data.Resistive is not { } r || !r[k];
        var sums = new double[4];
        var counts = new int[4];
        var seeds = new double[RuntimeEvaluator.MaxInputs];
        foreach (var (k, p) in data.X.Select((p, k) => (k, p)))
        {
            // Each point at its own temperature and, when Qd is trapped, its own trap states (its DC ones when it has none).
            program.DcSeeds(p.Vgs, p.Vds, data.TemperatureOf(k), seeds);
            if (program.Traps is not null && data.Phi?[k] is { } own) own.CopyTo(seeds, program.TrapLane);
            var (c11, c12, c21, c22) = Capacitances(program, seeds);
            double[] model = [c11, c12, c21, c22];
            for (int i = 0; i < 4; i++)
                if (Counts(i, k)) { sums[i] += Math.Pow(model[i] - measured[i][k], 2); counts[i]++; }
        }
        var errors = new Dictionary<string, CapacitanceErrorRecord>(StringComparer.Ordinal);
        for (int i = 0; i < 4; i++)
        {
            var kept = measured[i].Where((_, k) => Counts(i, k)).ToArray();
            double rms = Math.Sqrt(sums[i] / Math.Max(1, counts[i])), range = kept.Length == 0 ? 0 : kept.Max() - kept.Min();
            errors[ChargeFitRecord.Capacitances[i]] = new CapacitanceErrorRecord(rms, range > 0 ? rms / range : 0);
        }
        return errors;
    }

    /// <summary>The span a C–V slice sweeps over the measured <paramref name="values"/>: theirs, or a volt either side of a
    /// single level — the flat lines of linear charges through their one bias (R-mc17-6).</summary>
    public static (double Lo, double Hi) SliceSpan(IReadOnlyList<double> values)
    {
        double lo = values.Min(), hi = values.Max();
        return hi > lo ? (lo, hi) : (lo - 1, hi + 1);
    }

    /// <summary>
    /// The model's four capacitances along one voltage with the other fixed (R-mc8-4) — the 1-D slices the window draws
    /// against the data (MC-15): <paramref name="sweepGate"/> sweeps <c>vgs</c> at <c>vds = fixedValue</c>, else the
    /// reverse. One cube per capacitance over the swept axis.
    /// </summary>
    public static DataSet Slice(ComposedCoreProgram program, bool sweepGate, double fixedValue, double lo, double hi, int points = 101)
    {
        var v = Enumerable.Range(0, points).Select(k => lo + (hi - lo) * k / (points - 1)).ToArray();
        var c = new double[4][];
        for (int i = 0; i < 4; i++) c[i] = new double[points];
        for (int k = 0; k < points; k++)
        {
            var (c11, c12, c21, c22) = sweepGate ? Capacitances(program, v[k], fixedValue) : Capacitances(program, fixedValue, v[k]);
            (c[0][k], c[1][k], c[2][k], c[3][k]) = (c11, c12, c21, c22);
        }
        var axis = new Axis(sweepGate ? ComposedCoreProgram.Vgs : ComposedCoreProgram.Vds, v, "V");
        var ds = new DataSet();
        for (int i = 0; i < 4; i++) ds.Add(ChargeFitRecord.Capacitances[i], new DataCube([axis], c[i]));
        return ds;
    }

    private static string G(double v) => v.ToString("G3", CultureInfo.InvariantCulture);
}
