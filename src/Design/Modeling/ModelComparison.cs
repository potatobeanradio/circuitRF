// ================================================================
//  ModelComparison.cs  —  one model against another
//
//  `model compare <doc.cmc> --model A --versus B` puts two models of
//  one transistor through the same benches and reports where they
//  differ: S-parameters at the bias, and each PA class's loadpull — the
//  same loads, the same drive-up, the same compression — with the
//  differences A − B drawn as contours on the Smith chart (Pout, drain
//  efficiency, Gt, AM–PM).
//
//  Either model is a .cmodel (a composed model, whose equations and
//  network can be read) or a model folder (a part placed by its own
//  netlist, a device a worker evaluates). A class's loads are defined at
//  the intrinsic drain and carried out through a network, so they need
//  one model with intrinsic access: the first that has it sets them,
//  and both models see the same loads. Where each model would put the
//  class load itself is compared only when both have that access.
//
//  The document supplies the conditions: the large-signal measurement's
//  frequency, bias and size, and the I–V data's span, unless the options
//  state them; the data itself is not compared with here. With no
//  document the options must state the frequency and the bias, and R_opt
//  comes from model A's own largest drain current on the DC-IV grid.
// ================================================================
using System.Numerics;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Design.Circuit;
using CircuitRF.Engine;
using CircuitRF.Engine.Modeling;
using CircuitRF.Harmonica;
using RfCore.Data;
using RfCore.Loadpull;

namespace CircuitRF.Design.Modeling;

public static partial class ModelComparison
{
    private const string StepName = "compare";

    /// <summary>The metrics whose differences are drawn, with their units.</summary>
    public static readonly IReadOnlyList<(string Metric, string Label, string Unit)> DeltaMetrics =
    [
        ("Pout_dBm", "Pout", "dB"), ("Efficiency", "drain efficiency", "%"), ("Gt_dB", "Gt", "dB"), ("AMPM_deg", "AM–PM", "°"),
    ];

    /// <summary>The group a class section's two loadpulls are written under: the section's own group, then
    /// <c>_A</c> / <c>_B</c>.</summary>
    public static string ModelGroup(string sectionGroup, bool a) => sectionGroup + (a ? "_A" : "_B");

    /// <summary>
    /// Compares <paramref name="modelA"/> with <paramref name="modelB"/> under the conditions <paramref name="cmcPath"/>'s
    /// large-signal measurement was taken at, unless <paramref name="options"/> states them. <paramref name="size"/> places
    /// both at that size; by default the large-signal measurement's. A null <paramref name="modelA"/> is the document's
    /// current fit, exported into its cache as validation exports it.
    /// </summary>
    public static ModelReport Generate(string? cmcPath, string? modelA, string modelB, ReportOptions? options = null,
                                       DeviceSize? size = null, RunControl? rc = null)
    {
        options ??= ReportOptions.Default;
        var o = options;
        if (cmcPath is null)
        {
            if (modelA is null) throw new ModelingException(StepName, "with no document, model A is a .cmodel or a model folder.");
            // No document: both models are placed at the composed one's base size (A's when both are composed), so a part
            // is not left at its own default size beside it. Two parts take their own defaults unless a size is stated.
            var periphery = new[] { modelA, modelB }.Select(m => Path.GetFullPath(m))
                .Where(m => File.Exists(m) && m.EndsWith(".cmodel", StringComparison.OrdinalIgnoreCase))
                .Select(m => CmodelFile.Read(m).BasePeriphery).FirstOrDefault();
            return Generate(null, new CmcDocument { Kind = CmcKind.Active, BasePeriphery = periphery }, modelA, modelB, o, size, rc);
        }
        cmcPath = Path.GetFullPath(cmcPath);
        return Generate(cmcPath, CmcFile.Read(cmcPath), modelA, modelB, o, size, rc);
    }

    private static ModelReport Generate(string? cmcPath, CmcDocument doc, string? modelA, string modelB, ReportOptions o,
                                        DeviceSize? size, RunControl? rc)
    {
        string pathB = Path.GetFullPath(modelB);
        if (!File.Exists(pathB) && !Directory.Exists(pathB)) throw new ModelingException(StepName, $"'{modelB}' does not exist.");
        string pathA, work;
        IReadOnlyDictionary<string, NormalisedData> data;
        if (cmcPath is not null) (pathA, data, work) = ModelValidation.Prepare(cmcPath, doc, modelA, rc);
        else
        {
            // No document: no data, and a work folder of the comparison's own for the files a testbench names (a loadpull grid).
            pathA = Path.GetFullPath(modelA!);
            if (!File.Exists(pathA) && !Directory.Exists(pathA)) throw new ModelingException(StepName, $"'{modelA}' does not exist.");
            data = new Dictionary<string, NormalisedData>();
            work = Path.Combine(Path.GetTempPath(), "circuitRF-compare",
                                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(pathA + "\n" + pathB)))[..16]);
            Directory.CreateDirectory(work);
            cmcPath = Path.Combine(work, "none.cmc");
        }
        bool noDocument = doc.DataSets.Count == 0 && !File.Exists(cmcPath);

        ModelValidation.Context Ctx(string p, DeviceSize? at)
        {
            var part = Directory.Exists(p) ? ValidationPart.Open(p) : null;
            return new ModelValidation.Context(cmcPath, doc, data, p, part is null ? CmodelFile.Read(p) : null,
                                               ValidationSettings.Default with { MaxHarmonic = o.MaxHarmonic }, work, rc) { Part = part, At = at };
        }

        bool sizeStated = size is not null;
        // The size: stated, else the large-signal measurement's, else the document's base size.
        var probe = Ctx(pathA, null);
        var measuredSet = MeasuredSet(doc);
        size ??= measuredSet is { } ms ? DeviceSizes.Of(doc, ms) : null;
        size ??= DeviceSizes.Base(doc);
        var a = Ctx(pathA, size);
        var b = Ctx(pathB, size);
        // The document's own fit is named after the document: its export in the cache is called model.cmodel.
        string nameA = modelA is null ? Path.GetFileNameWithoutExtension(cmcPath) : Name(a), nameB = Name(b);
        if (nameA == nameB) { nameA += " (A)"; nameB += " (B)"; }

        // The reference: the first model with intrinsic access sets the class loads both models see.
        var reference = a.Composed is not null ? a : b.Composed is not null ? b : null;
        double t = reference?.Model.Temperature.Mode == TemperatureMode.Single ? reference.Model.Temperature.T0 : 25;

        var basis = new List<string>();
        var (f0, vds, vgsA, vgsB, zs) = Conditions(o, a, b, t, basis, rc);
        double idqA = Idq(a, vgsA, vds, t), idqB = Idq(b, vgsB, vds, t);
        basis.Add($"Quiescent drain current: A {Ma(idqA)} at Vgs {G(vgsA)} V, B {Ma(idqB)} at Vgs {G(vgsB)} V, Vds {G(vds)} V");
        rc?.ThrowIfCancellationRequested();
        var dciv = o.Dc ? Dciv(a, b, doc, data, vgsA, vds, t, o, rc) : null;
        double dataImax = ModelValidationReport.DataImax(doc, data) * (size is { } z && DeviceSizes.Base(doc) is { } bz ? DeviceSizes.Ratio(z, bz) : 1.0);
        double imax = dataImax > 0 ? dataImax : dciv?.ImaxA ?? double.NaN;
        double ropt = o.RoptOhms ?? (imax > 0 ? 2 * 0.9 * vds / imax : 50);
        basis.Add(o.RoptOhms is not null ? $"R_opt: {G(ropt)} Ω, as stated"
            : dataImax > 0 ? $"R_opt: {G(ropt)} Ω = 2 × 0.9 Vds / Imax, Imax {G(imax * 1e3)} mA the I–V data's largest current at this size"
            : imax > 0 ? $"R_opt: {G(ropt)} Ω = 2 × 0.9 Vds / Imax, Imax {G(imax * 1e3)} mA model A's largest drain current on the DC-IV grid"
            : $"R_opt: {G(ropt)} Ω — no I–V data and no DC-IV grid to take Imax from; state it with --ropt");
        // The source matches the reference model's input, else model A's: the match is taken at the device's terminals, so a
        // part needs no intrinsic access for it.
        var matched = reference ?? a;
        zs ??= ModelValidationReport.InputMatch(matched, f0, matched == a ? vgsA : vgsB, vds, ropt, t);
        basis.Add(o.SourceZ is null ? $"Source: {Zs(zs.Value)} Ω, the conjugate of {(matched == a ? nameA : nameB)}'s input at the bias with R_opt on the drain"
                                    : $"Source: {Zs(zs.Value)} Ω, as stated");
        if (size is not null)
            basis.Add($"Size: {size}" + (noDocument ? (sizeStated ? ", as stated" : ", the composed model's base size") :
                                         measuredSet is not null && o.Vgs is null ? $", as '{measuredSet.Name}' was measured" : ""));
        else basis.Add("Size: each part at its own default size — state one with --size to place both at the same size");

        var sections = new List<ReportSection>
        {
            new("Conditions", new DataSet(), [$"A: {nameA} — {(modelA is null ? "the document's current fit" : Describe(a))}",
                                              $"B: {nameB} — {Describe(b)}", .. basis], new Dictionary<string, string>()),
        };
        rc?.ThrowIfCancellationRequested();
        if (dciv is not null) sections.Add(dciv.Section);
        if (o.SParams) sections.Add(SParams(a, b, nameA, nameB, f0, vgsA, vgsB, idqA, idqB, vds, t, o));
        if (o.Noise) sections.Add(Noise(a, b, nameA, nameB));

        var other = reference is null ? null : reference == a ? b : a;
        if (o.PaModes)
        {
            C2[]? drainRef = null; double c22Ref = double.NaN;
            if (reference is not null)
            {
                var program = ComposedCoreProgram.Compile(reference.Model, StepName);
                c22Ref = ModelValidationReport.OutputCapacitance(reference, program, reference == a ? vgsA : vgsB, vds, t).C22;
                drainRef = ComposedClassLoads.DrainTwoPort(ComposedNetworkTemplate.Build(reference.Model.Network), reference.N,
                                                           reference.Model.BasePeriphery.Fingers, 1.0, f0, o.MaxHarmonic);
            }
            // Both with intrinsic access: where the other would put each class load itself — the one intrinsic comparison.
            C2[]? drainOther = null; double c22Other = double.NaN;
            if (other?.Composed is not null)
            {
                var program = ComposedCoreProgram.Compile(other.Model, StepName);
                c22Other = ModelValidationReport.OutputCapacitance(other, program, other == a ? vgsA : vgsB, vds, t).C22;
                drainOther = ComposedClassLoads.DrainTwoPort(ComposedNetworkTemplate.Build(other.Model.Network), other.N,
                                                             other.Model.BasePeriphery.Fingers, 1.0, f0, o.MaxHarmonic);
            }
            foreach (var cls in o.Modes)
            {
                rc?.ThrowIfCancellationRequested();
                sections.Add(Class(a, b, nameA, nameB, cls, reference, drainRef, c22Ref, other, drainOther, c22Other,
                                   f0, vgsA, vgsB, idqA, idqB, vds, ropt, zs.Value, t, o));
            }
        }

        var card = new ReportCard
        {
            Model = $"A {nameA} against B {nameB}", Comparison = true,
            Document = noDocument ? "none" : Path.GetFileName(cmcPath),
            Scores = [.. sections.SelectMany(s => s.Scores)],
            Validity =
            [
                "A model compared with another model, not with measurement: the grades say how closely the two agree, against the " +
                "validation's own tolerances (Pout and Gt 0.5 dB, drain efficiency 3 points, AM–PM 5°, a load VSWR 1.5).",
                reference is null
                    ? "Neither model has intrinsic access, so the class loads are the classes' intrinsic loads placed at the device plane."
                    : $"The class loads are defined at {(reference == a ? nameA : nameB)}'s intrinsic drain and carried out through its network; both models see them.",
                other?.Composed is not null ? "Both models have intrinsic access: each class table compares where each would put the class load."
                                            : "Where each model would put a class load is not compared: one model is a part placed by its own netlist.",
            ],
            Methods = [$"A: {nameA}", $"B: {nameB}", "Δ = A − B at each load both models drove to the compression."],
            Simulation = [$"Harmonic balance: {ValidationBench.HbText(o.MaxHarmonic)}",
                          .. o.SParams ? ["S-parameters at the bias, 50 Ω ports."] : (string[])[],
                          .. dciv is null ? (string[])[] : ["DC-IV: both models at the same terminal voltages, DC Newton."],
                          .. sections.Any(s => s.Name == ModelValidationReport.NoiseSection && s.Data.Cubes.Count > 0)
                              ? ["Noise: the S-parameter analysis with noise at each measured noise bias, 50 Ω ports."] : (string[])[]],
            Sections = [.. sections.Select(s => new SectionText(s.Name, s.Conditions, s.Lines, [.. s.Files.Keys])
                            { Tables = s.Tables, TableNotes = s.TableNotes, TablesSummarise = s.TablesSummarise,
                              ResultTables = s.ResultTables, ResultNotes = s.ResultNotes,
                              ConditionTables = s.ConditionTables, ConditionNotes = s.ConditionNotes })],
        };
        return new ModelReport(pathA, sections) { Card = card };
    }

    /// <summary>Where a comparison's folder goes by default: <c>&lt;A&gt;-vs-&lt;B&gt;</c> beside the document, or in the
    /// current directory with none.</summary>
    public static string DefaultFolder(string? cmcPath, string modelA, string modelB) =>
        Path.Combine(cmcPath is null ? Directory.GetCurrentDirectory() : Path.GetDirectoryName(Path.GetFullPath(cmcPath))!,
                     $"{Path.GetFileNameWithoutExtension(modelA.TrimEnd('/', '\\'))}-vs-{Path.GetFileNameWithoutExtension(modelB.TrimEnd('/', '\\'))}");

    // ── conditions ───────────────────────────────────────────────────────────

    private static CmcDataSet? MeasuredSet(CmcDocument doc) =>
        doc.DataSets.FirstOrDefault(s => s.Kind == DataSetKind.LargeSignal && s.Conditions.LargeSignal is
                                         { Measurement: LargeSignalMeasurement.PowerSweep or LargeSignalMeasurement.Loadpull });

    /// <summary>The frequency, the drain voltage, each model's gate voltage and the source: stated, else as the large-signal
    /// measurement was taken — a measured quiescent current is drawn by each model at its own gate voltage.</summary>
    private static (double F0, double Vds, double VgsA, double VgsB, Complex? Zs) Conditions(
        ReportOptions o, ModelValidation.Context a, ModelValidation.Context b, double t, List<string> basis, RunControl? rc)
    {
        var ma = (o.Vgs is null && o.Idq is null) || o.Vds is null || o.FrequencyHz is null ? ModelValidation.MeasuredPaConditions(a) : null;
        var mb = o.Vgs is null && o.Idq is null && ma is not null ? ModelValidation.MeasuredPaConditions(b) : null;
        double f0 = o.FrequencyHz ?? ma?.C.FrequencyHz
                    ?? throw new ModelingException(StepName, "no large-signal measurement states a frequency: give one with --freq.");
        double vds = o.Vds ?? ma?.C.Vds ?? throw new ModelingException(StepName,
            "no large-signal measurement states a bias: give one with --bias vgs,vds, or --vds with --idq.");
        double vgsA, vgsB;
        if (o.Idq is { } idqStated)
        {
            double start = o.Vgs ?? ma?.C.Vgs ?? 0;
            vgsA = VgsFor(a, idqStated, vds, t, start);
            vgsB = VgsFor(b, idqStated, vds, t, start);
            basis.Add($"Bias: Vds {G(vds)} V, Idq {Ma(idqStated)} as stated: A draws it at Vgs {G(vgsA)} V, B at Vgs {G(vgsB)} V");
        }
        else if (o.Vgs is { } v) { vgsA = vgsB = v; basis.Add($"Bias: Vgs {G(v)} V, Vds {G(vds)} V, as stated"); }
        else if (ma is { C.Vgs: { } va } && mb is { C.Vgs: { } vb })
        {
            vgsA = va; vgsB = vb;
            basis.Add(ma.Value.C.IdQuiescent is { } iq
                ? $"Bias: as measured in '{ma.Value.Set}' — Vds {G(vds)} V, Idq {G(iq * 1e3)} mA: A draws it at Vgs {G(va)} V, B at Vgs {G(vb)} V"
                : $"Bias: as measured in '{ma.Value.Set}' — Vgs {G(va)} V, Vds {G(vds)} V");
        }
        else throw new ModelingException(StepName, "no large-signal measurement states a gate bias: give one with --bias vgs,vds, or --idq.");
        basis.Add(o.FrequencyHz is null ? $"Frequency: {ModelValidation.GHz(f0)} GHz, as measured in '{ma!.Value.Set}'"
                                        : $"Frequency: {ModelValidation.GHz(f0)} GHz, as stated");
        basis.Add(ModelValidation.Ambient(a, [t]));
        return (f0, vds, vgsA, vgsB, o.SourceZ);
    }

    private static string Name(ModelValidation.Context c) =>
        c.Part is { } part ? part.Cell : Path.GetFileNameWithoutExtension(c.ModelPath);

    private static string Describe(ModelValidation.Context c) =>
        c.Part is not null ? $"a part placed by its own netlist ({c.ModelPath}); no intrinsic access"
                           : $"a composed model ({c.ModelPath})";

    // ── DC-IV ────────────────────────────────────────────────────────────────

    private sealed record DcivResult(ReportSection Section, double ImaxA);

    /// <summary>
    /// Both models' drain and gate currents at the same terminal voltages: an Id–Vds family over a grid of gate voltages,
    /// and a transfer sweep with its transconductance at the bias drain voltage. The grid is stated, else the I–V data's
    /// span, else one around the bias.
    /// </summary>
    private static DcivResult? Dciv(ModelValidation.Context a, ModelValidation.Context b, CmcDocument doc,
                                    IReadOnlyDictionary<string, NormalisedData> data, double vgsBias, double vds, double t,
                                    ReportOptions o, RunControl? rc)
    {
        double lo, hi, step, vdsMax;
        string basis;
        if (o.DcivGrid is { } given) { (lo, hi, step, vdsMax) = given; basis = "as stated"; }
        else if (DataSpan(doc, data) is { } span)
        {
            (lo, hi, vdsMax) = (span.Lo, span.Hi, span.VdsMax);
            step = (hi - lo) / Math.Clamp(span.Lines - 1, 1, 10);
            basis = $"the span of the I–V data '{span.Set}'";
        }
        else
        {
            lo = Math.Round((vgsBias - 1.0) * 20) / 20;
            hi = Math.Round((vgsBias + 0.8) * 20) / 20;
            step = 0.2;
            vdsMax = 2 * vds;
            basis = "around the bias: Vgs from 1 V below it to 0.8 V above, Vds to twice the bias";
        }
        if (!(hi > lo) || !(step > 0) || !(vdsMax > 0)) return null;
        int nVgs = Math.Min(25, (int)Math.Floor((hi - lo) / step + 1e-9) + 1), nVds = 41, nT = 61;
        double[] vgsLines = [.. Enumerable.Range(0, nVgs).Select(k => lo + k * step)];
        double[] vdsPts = [.. Enumerable.Range(0, nVds).Select(k => vdsMax * k / (nVds - 1))];
        double[] vgsT = [.. Enumerable.Range(0, nT).Select(k => lo + (hi - lo) * k / (nT - 1))];
        rc?.BeginStage("Comparing DC-IV", 2 * (nVgs * nVds + nT));

        (double[] Id, double[] Ig, double[] IdT, double[] IgT) Run(ModelValidation.Context c)
        {
            string device = c.Device(false, "g", "d");
            var settings = HbCircuitRun.Settings();
            var pts = vgsLines.SelectMany(vg => vdsPts.Select(vd => (vg, vd))).Concat(vgsT.Select(vg => (vg, vd: vds))).ToArray();
            var id = new double[pts.Length];
            var ig = new double[pts.Length];
            System.Threading.Tasks.Parallel.For(0, pts.Length,
                new ParallelOptions { CancellationToken = rc?.Token ?? CancellationToken.None, MaxDegreeOfParallelism = Environment.ProcessorCount }, k =>
            {
                (id[k], ig[k]) = (double.NaN, double.NaN);
                try
                {
                    var (lib, tb) = new Core.Netlist.CnlReader().Read(ValidationBench.Dc("compare", device, t, pts[k].vg, pts[k].vd));
                    using var nl = new Core.Elaboration.Elaborator(lib).Elaborate(tb);
                    var r = NonlinearDcEngine.Run(nl, settings);
                    if (r.Converged) (ig[k], id[k]) = (r.ProbeCurrents["IPG"], r.ProbeCurrents["IPD"]);
                }
                catch (Exception ex) when (ex is ModelingException or InvalidOperationException or ArgumentException) { }
                rc?.TickStage();
            });
            int grid = nVgs * nVds;
            return (id[..grid], ig[..grid], id[grid..], ig[grid..]);
        }
        var ra = Run(a);
        var rb = Run(b);
        rc?.ThrowIfCancellationRequested();

        var ax = new Axis("Vgs", vgsLines, "V");
        var vx = new Axis("Vds", vdsPts, "V");
        var tx = new Axis("Vgs_transfer", vgsT, "V");
        double[] dId = [.. ra.Id.Zip(rb.Id, (x, y) => x - y)];
        var ds = new DataSet();
        foreach (var (tag, r) in new[] { ("A", ra), ("B", rb) })
        {
            ds.Add($"Id.{tag}", new DataCube([ax, vx], r.Id));
            ds.Add($"Ig.{tag}", new DataCube([ax, vx], r.Ig));
            ds.Add($"IdT.{tag}", new DataCube([tx], r.IdT));
            ds.Add($"IgT.{tag}", new DataCube([tx], r.IgT));
            ds.Add($"gm.{tag}", new DataCube([tx], Gm(vgsT, r.IdT)));
        }
        ds.Add("dId", new DataCube([ax, vx], dId));

        // Agreement: the RMS of A − B over the grid as a fraction of A's range (validation's own measure), and the worst line.
        var both = Enumerable.Range(0, dId.Length).Where(k => double.IsFinite(dId[k])).ToArray();
        double range = both.Length > 0 ? both.Max(k => ra.Id[k]) - both.Min(k => ra.Id[k]) : double.NaN;
        double Rms(IEnumerable<int> ks) { var l = ks.ToList(); return l.Count > 0 ? Math.Sqrt(l.Average(k => dId[k] * dId[k])) : double.NaN; }
        double rel = Rms(both) / range;
        var worst = Enumerable.Range(0, nVgs).Select(i => (Vgs: vgsLines[i], Rel: Rms(both.Where(k => k / nVds == i)) / range))
                              .Where(x => double.IsFinite(x.Rel)).OrderByDescending(x => x.Rel).FirstOrDefault();
        int kMax = both.Length > 0 ? both.MaxBy(k => Math.Abs(dId[k])) : -1;
        double imaxA = ra.Id.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Max(), imaxB = rb.Id.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Max();
        double[] gmA = ds["gm.A"].RealValues, gmB = ds["gm.B"].RealValues;
        int pA = PeakAt(gmA), pB = PeakAt(gmB);
        int failedA = ra.Id.Concat(ra.IdT).Count(v => !double.IsFinite(v)), failedB = rb.Id.Concat(rb.IdT).Count(v => !double.IsFinite(v));
        double IgMax(double[] ig) => ig.Where(double.IsFinite).Select(Math.Abs).DefaultIfEmpty(double.NaN).Max();
        var lines = new List<string>
        {
            $"Id, A − B: RMS {Pct(rel)} of A's range ({Ma(range)})" + (worst.Rel > 0 ? $", {Pct(worst.Rel)} on the worst line (Vgs {G(worst.Vgs)} V)" : "") +
            (kMax >= 0 ? $"; largest |ΔId| {Ma(Math.Abs(dId[kMax]))} at Vgs {G(vgsLines[kMax / nVds])} V, Vds {G(vdsPts[kMax % nVds])} V" : ""),
            $"Largest drain current on the grid: A {Ma(imaxA)}, B {Ma(imaxB)}",
            $"At Vds {G(vds)} V: peak gm A {Ms(pA >= 0 ? gmA[pA] : double.NaN)} at Vgs {(pA >= 0 ? G(vgsT[pA]) : "—")} V, " +
            $"B {Ms(pB >= 0 ? gmB[pB] : double.NaN)} at Vgs {(pB >= 0 ? G(vgsT[pB]) : "—")} V",
            $"Largest gate current on the grid: A {Ma(IgMax(ra.Ig))}, B {Ma(IgMax(rb.Ig))}",
        };
        if (failedA + failedB > 0) lines.Add($"Did not converge: A {failedA}, B {failedB} of {ra.Id.Length + ra.IdT.Length} points each");
        double tol = a.Tol.IvRelative;
        Grade Band(double x) => !double.IsFinite(x) ? Grade.Red : x <= tol ? Grade.Green : x <= 2 * tol ? Grade.Yellow : Grade.Red;
        var scores = new List<ScoreRow>
        {
            new("DC-IV", "Id agreement", $"A − B RMS {Pct(rel)} of A's range", Band(rel), Meaning(Band(rel), "drain current")),
        };
        if (worst.Rel > 0)
            scores.Add(new("DC-IV", "Worst Id line", $"Vgs {G(worst.Vgs)} V: {Pct(worst.Rel)} of A's range", Band(worst.Rel), Meaning(Band(worst.Rel), "drain current on that line")));
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DCIV_A.cnl"] = ValidationBench.Dc("DC-IV A", a.Device(false, "g", "d"), t, vgsBias, vds),
            ["DCIV_B.cnl"] = ValidationBench.Dc("DC-IV B", b.Device(false, "g", "d"), t, vgsBias, vds),
        };
        var section = new ReportSection("DC-IV", ds, lines, files)
        {
            // The quantities each model gives, side by side; the agreement line above them.
            ResultTables =
            [
                new ReportTable("", ["Quantity", "A", "B"],
                [
                    ["Largest drain current on the grid", Ma(imaxA), Ma(imaxB)],
                    [$"Peak gm at Vds {G(vds)} V", Ms(pA >= 0 ? gmA[pA] : double.NaN), Ms(pB >= 0 ? gmB[pB] : double.NaN)],
                    ["Vgs of the peak gm", pA >= 0 ? $"{G(vgsT[pA])} V" : "—", pB >= 0 ? $"{G(vgsT[pB])} V" : "—"],
                    ["Largest gate current on the grid", Ma(IgMax(ra.Ig)), Ma(IgMax(rb.Ig))],
                ]),
            ],
            ResultNotes = [lines[0], .. lines.Skip(4)],
            Conditions =
            [
                $"Grid: Vgs {G(lo)} to {G(vgsLines[^1])} V by {G(step)} V ({nVgs} lines), Vds 0 to {G(vdsMax)} V ({nVds} points); {basis}",
                $"Transfer: Vgs {G(lo)} to {G(hi)} V ({nT} points) at Vds {G(vds)} V, gm by central differences",
                "Both models at the same terminal voltages, at the size the comparison places them",
                ModelValidation.Ambient(a, [t]),
                "Agreement: the RMS of A − B over the grid as a fraction of A's current range, graded on the validation's I–V tolerance " +
                $"({Pct(tol)})",
            ],
            Scores = scores,
        };
        return new DcivResult(section, imaxA);
    }

    /// <summary>The I–V data's gate-voltage span, largest drain voltage and line count: the DC-IV set with the most points.</summary>
    private static (string Set, double Lo, double Hi, double VdsMax, int Lines)? DataSpan(CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data)
    {
        var best = doc.DataSets.Where(s => s.Kind == DataSetKind.DcIv && data.ContainsKey(s.Name))
                      .Select(s => (s.Name, P: data[s.Name].Points.Where(p => !p.Excluded && double.IsFinite(p.Id) && double.IsFinite(p.Vgs) && double.IsFinite(p.Vds)).ToList()))
                      .Where(x => x.P.Count > 0).OrderByDescending(x => x.P.Count).FirstOrDefault();
        if (best.P is null) return null;
        return (best.Name, best.P.Min(p => p.Vgs), best.P.Max(p => p.Vgs), best.P.Max(p => p.Vds),
                best.P.Select(p => Math.Round(p.Vgs, 3)).Distinct().Count());
    }

    /// <summary>dId/dVgs by central differences, one-sided at the ends.</summary>
    private static double[] Gm(double[] v, double[] id)
    {
        int n = v.Length;
        var g = new double[n];
        for (int k = 0; k < n; k++)
        {
            int i0 = Math.Max(0, k - 1), i1 = Math.Min(n - 1, k + 1);
            g[k] = i1 > i0 ? (id[i1] - id[i0]) / (v[i1] - v[i0]) : double.NaN;
        }
        return g;
    }

    private static int PeakAt(double[] x)
    {
        int best = -1;
        for (int k = 0; k < x.Length; k++) if (double.IsFinite(x[k]) && (best < 0 || x[k] > x[best])) best = k;
        return best;
    }

    private static string Pct(double fraction) => double.IsFinite(fraction) ? $"{G(100 * fraction)} %" : "—";
    private static string Ms(double siemens) => double.IsFinite(siemens) ? $"{G(siemens * 1e3)} mS" : "—";

    // ── S-parameters ─────────────────────────────────────────────────────────

    private static ReportSection SParams(ModelValidation.Context a, ModelValidation.Context b, string nameA, string nameB,
                                         double f0, double vgsA, double vgsB, double idqA, double idqB, double vds, double t, ReportOptions o)
    {
        var fs = a.Doc.DataSets.Where(s => s.Kind == DataSetKind.SParams && a.Data.ContainsKey(s.Name))
                  .SelectMany(s => a.Data[s.Name].FrequenciesHz ?? []).ToList();
        double lo = fs.Count > 0 ? fs.Min() : f0 / 10, hi = fs.Count > 0 ? fs.Max() : 3 * f0;
        double[] f = [.. Enumerable.Range(0, 101).Select(k => lo + (hi - lo) * k / 100.0)];
        Complex[,,] Run(ModelValidation.Context c, double vgs)
        {
            var (lib, tb) = new Core.Netlist.CnlReader().Read(ValidationBench.SParams("compare", c.Device(false, "g", "d"), t, vgs, vds, f, 50));
            using var nl = new Core.Elaboration.Elaborator(lib).Elaborate(tb);
            var s = SParameterEngine.Run(nl, f, HbCircuitRun.Settings())["S"];
            var r = new Complex[f.Length, 2, 2];
            for (int k = 0; k < f.Length; k++)
                for (int i = 0; i < 2; i++)
                    for (int j = 0; j < 2; j++) r[k, i, j] = (Complex)s[k, i, j];
            return r;
        }
        var sa = Run(a, vgsA);
        var sb = Run(b, vgsB);
        var axis = new Axis("freq", f, "Hz");
        var ds = new DataSet();
        int n = f.Length;
        double[] v11 = new double[n], v22 = new double[n], d11 = new double[n], d22 = new double[n], d21 = new double[n];
        // A near-lossless reflection is graded apart, as validation does: where either model puts S11 (or S22) at the Smith
        // chart's edge the VSWR between them is the ratio of two small resistances, and an input that is almost pure
        // reactance read as a large disagreement where |ΔS| was a hundredth. The VSWR is still drawn and reported there,
        // with |ΔS| beside it; only the grade leaves those frequencies out.
        bool[] edge11 = new bool[n], edge22 = new bool[n];
        for (int k = 0; k < n; k++)
        {
            v11[k] = RfCore.RfHelpers.VswrFromGamma(sa[k, 0, 0], sb[k, 0, 0]);
            v22[k] = RfCore.RfHelpers.VswrFromGamma(sa[k, 1, 1], sb[k, 1, 1]);
            d11[k] = Complex.Abs(sa[k, 0, 0] - sb[k, 0, 0]);
            d22[k] = Complex.Abs(sa[k, 1, 1] - sb[k, 1, 1]);
            d21[k] = Complex.Abs(sa[k, 1, 0] - sb[k, 1, 0]);
            edge11[k] = Math.Max(Complex.Abs(sa[k, 0, 0]), Complex.Abs(sb[k, 0, 0])) > ModelValidation.NearLossless;
            edge22[k] = Math.Max(Complex.Abs(sa[k, 1, 1]), Complex.Abs(sb[k, 1, 1])) > ModelValidation.NearLossless;
        }
        foreach (var (tag, s) in new[] { ("A", sa), ("B", sb) })
            foreach (var (nm, i, j) in new[] { ("S11", 0, 0), ("S21", 1, 0), ("S12", 0, 1), ("S22", 1, 1) })
                ds.Add($"{nm}.{tag}", new DataCube([axis], [.. Enumerable.Range(0, n).Select(k => s[k, i, j])]));
        ds.Add("VSWR_S11", new DataCube([axis], v11));
        ds.Add("VSWR_S22", new DataCube([axis], v22));
        ds.Add("Edge_S11", new DataCube([axis], [.. edge11.Select(e => e ? 1.0 : 0.0)]));
        ds.Add("Edge_S22", new DataCube([axis], [.. edge22.Select(e => e ? 1.0 : 0.0)]));
        ds.Add("dS11", new DataCube([axis], d11));
        ds.Add("dS22", new DataCube([axis], d22));
        ds.Add("dS21", new DataCube([axis], d21));
        static double Med(IEnumerable<double> x) { var v = x.Where(double.IsFinite).Order().ToList(); return v.Count > 0 ? v[v.Count / 2] : double.NaN; }
        static double Max(IEnumerable<double> x) { var v = x.Where(double.IsFinite).ToList(); return v.Count > 0 ? v.Max() : double.NaN; }
        IEnumerable<double> Graded(double[] v, bool[] edge) => v.Where((_, k) => !edge[k]);
        int k0 = Enumerable.Range(0, n).MinBy(k => Math.Abs(f[k] - f0));
        string Apart(string name, double[] v, double[] d, bool[] edge) =>
            edge.Any(e => e)
                ? $"; at the {edge.Count(e => e)} frequencies where |{name}| is above {G(ModelValidation.NearLossless)} " +
                  $"({ModelValidation.GHz(f.Where((_, k) => edge[k]).Min())}–{ModelValidation.GHz(f.Where((_, k) => edge[k]).Max())} GHz), not graded: " +
                  $"VSWR median {G(Med(v.Where((_, k) => edge[k])))}, max {G(Max(v.Where((_, k) => edge[k])))}, |Δ{name}| max {G(Max(d.Where((_, k) => edge[k])))}"
                : "";
        string AtF0(string name, double[] v, double[] d, bool[] edge) =>
            $"VSWR {G(v[k0])}, |Δ{name}| {G(d[k0])}" + (edge[k0] ? $" (|{name}| above {G(ModelValidation.NearLossless)})" : "");
        var lines = new List<string>
        {
            $"S11: VSWR between the models where |S11| ≤ {G(ModelValidation.NearLossless)} median {G(Med(Graded(v11, edge11)))}, max {G(Max(Graded(v11, edge11)))}; |ΔS11| median {G(Med(d11))}, max {G(Max(d11))}" + Apart("S11", v11, d11, edge11),
            $"S22: VSWR between the models where |S22| ≤ {G(ModelValidation.NearLossless)} median {G(Med(Graded(v22, edge22)))}, max {G(Max(Graded(v22, edge22)))}; |ΔS22| median {G(Med(d22))}, max {G(Max(d22))}" + Apart("S22", v22, d22, edge22),
            $"S21: |ΔS21| median {G(Med(d21))}, max {G(Max(d21))}",
            $"At {ModelValidation.GHz(f0)} GHz: S11 {AtF0("S11", v11, d11, edge11)}; S22 {AtF0("S22", v22, d22, edge22)}; " +
            $"|S21| A {G(20 * Math.Log10(Complex.Abs(sa[k0, 1, 0])))} dB, B {G(20 * Math.Log10(Complex.Abs(sb[k0, 1, 0])))} dB",
        };
        double vt = a.Tol.ImpedanceVswr;
        Grade Band(double x) => !double.IsFinite(x) ? Grade.Green : x <= vt ? Grade.Green : x <= 2 * vt - 1 ? Grade.Yellow : Grade.Red;
        double m11 = Med(Graded(v11, edge11)), m22 = Med(Graded(v22, edge22));
        var scores = new List<ScoreRow>
        {
            new("S", "S11 agreement", $"VSWR between the models median {G(m11)} where |S11| ≤ {G(ModelValidation.NearLossless)}; |ΔS11| median {G(Med(d11))}", Band(m11), Meaning(Band(m11), "input match")),
            new("S", "S22 agreement", $"VSWR between the models median {G(m22)} where |S22| ≤ {G(ModelValidation.NearLossless)}; |ΔS22| median {G(Med(d22))}", Band(m22), Meaning(Band(m22), "output match")),
        };
        IReadOnlyList<string> SRow(string name, double[]? v, bool[]? edge, double[] d) =>
            [name, v is null ? "—" : G(Med(Graded(v, edge!))), v is null ? "—" : G(Max(Graded(v, edge!))), G(Med(d)), G(Max(d)),
             v is null ? "—" : G(v[k0]) + (edge![k0] ? " *" : ""), G(d[k0])];
        var sNotes = new List<string>();
        if (edge11.Any(e => e) || edge22.Any(e => e))
            sNotes.Add($"VSWR medians and maxima leave out the frequencies where |S| is above {G(ModelValidation.NearLossless)}" +
                       Apart("S11", v11, d11, edge11) + Apart("S22", v22, d22, edge22));
        if (edge11[k0] || edge22[k0]) sNotes.Add($"* |S| above {G(ModelValidation.NearLossless)} at {ModelValidation.GHz(f0)} GHz");
        sNotes.Add($"|S21| at {ModelValidation.GHz(f0)} GHz: A {G(20 * Math.Log10(Complex.Abs(sa[k0, 1, 0])))} dB, B {G(20 * Math.Log10(Complex.Abs(sb[k0, 1, 0])))} dB");
        return new ReportSection("S", ds, lines, new Dictionary<string, string>())
        {
            ResultTables =
            [
                new ReportTable("", ["Entry", "VSWR median", "VSWR max", "|Δ| median", "|Δ| max", $"VSWR at {ModelValidation.GHz(f0)} GHz", $"|Δ| at {ModelValidation.GHz(f0)} GHz"],
                    [SRow("S11", v11, edge11, d11), SRow("S22", v22, edge22, d22), SRow("S21", null, null, d21)]).WithoutEmptyColumns(),
            ],
            ResultNotes = sNotes,
            Conditions = [$"Bias: A Vgs {G(vgsA)} V, Idq {Ma(idqA)}; B Vgs {G(vgsB)} V, Idq {Ma(idqB)}; Vds {G(vds)} V; " +
                          $"{n} frequencies {ModelValidation.GHz(lo)}–{ModelValidation.GHz(hi)} GHz, 50 Ω ports",
                          $"VSWR between the two answers: s = (z₂ − z₁)/(z₂ + z₁*), (1 + |s|)/(1 − |s|) — 1 where they agree. It is drawn at every frequency " +
                          $"and graded where both |S| ≤ {G(ModelValidation.NearLossless)}: at the chart's edge it is the ratio of two small resistances, so a large " +
                          "VSWR there can come with a |ΔS| of a hundredth; read it beside the |ΔS| plot"],
            Scores = scores,
        };
    }

    private static string Meaning(Grade g, string what) => g switch
    {
        Grade.Green => $"The two models agree on the {what} within tolerance.",
        Grade.Yellow => $"The models differ on the {what} by up to twice the tolerance: a matching network designed on one is close for the other.",
        _ => $"The models disagree on the {what}: a design made on one will not behave the same on the other.",
    };

    // ── a PA class ───────────────────────────────────────────────────────────

    private static ReportSection Class(ModelValidation.Context a, ModelValidation.Context b, string nameA, string nameB, PaClass cls,
                                       ModelValidation.Context? reference, C2[]? drainRef, double c22Ref,
                                       ModelValidation.Context? other, C2[]? drainOther, double c22Other,
                                       double f0, double vgsA, double vgsB, double idqA, double idqB, double vds, double ropt, Complex zs, double t, ReportOptions o)
    {
        string label = ModelValidationReport.Label(cls);
        string g = string.Concat(label.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        var notes = new List<string>();
        int h = o.MaxHarmonic;
        Complex[] loads = reference is not null
            ? ComposedClassLoads.ExtrinsicLoads(cls, ropt, f0, c22Ref, drainRef!, notes)
            : [.. Enumerable.Range(1, h).Select(k => PaClassPresets.IntrinsicLoad(cls, k, ropt))];
        Complex g1 = (loads[0] - 50) / (loads[0] + 50);
        var grid = ModelValidationReport.Disc(g1, o.GammaRadius, o.Rings, o.Spokes);
        Complex[] s2 = [o.Source2f0 ?? ValidationBench.Short];
        var lpA = ModelValidation.LoadSweep(a, $"{label} A", t, f0, vgsA, vds, zs, s2, loads[1..], grid, o.PinStart, o.PinStep, o.PinMax, o.Compression, out string cnlA);
        var lpB = ModelValidation.LoadSweep(b, $"{label} B", t, f0, vgsB, vds, zs, s2, loads[1..], grid, o.PinStart, o.PinStep, o.PinMax, o.Compression, out string cnlB);
        var files = new Dictionary<string, string>(StringComparer.Ordinal) { [$"{g}_A.cnl"] = cnlA, [$"{g}_B.cnl"] = cnlB };

        // A power sweep of each model at the class load itself — the same impedance, f0 and every harmonic, for both — driven
        // past the loadpull's compression so saturation shows.
        double sweepCompression = o.Compression + SweepBeyondDb;
        var swA = ModelValidation.LoadSweep(a, $"{label} sweep A", t, f0, vgsA, vds, zs, s2, loads[1..], [g1], o.PinStart, o.PinStep, o.PinMax, sweepCompression, out string swCnlA);
        var swB = ModelValidation.LoadSweep(b, $"{label} sweep B", t, f0, vgsB, vds, zs, s2, loads[1..], [g1], o.PinStart, o.PinStep, o.PinMax, sweepCompression, out string swCnlB);
        files[$"{g}_sweep_A.cnl"] = swCnlA;
        files[$"{g}_sweep_B.cnl"] = swCnlB;
        var c = ConstraintSpec.AtCompression(o.Compression);
        var sA = new LoadpullSurface(lpA);
        var sB = new LoadpullSurface(lpB);

        // Each model's value at each load it drove to the compression; the difference where both did.
        string[] metrics = [.. DeltaMetrics.Select(m => m.Metric), "PAE"];
        Dictionary<int, double> At(LoadpullSurface s, string m)
        {
            var r = s.Reduce(0, m, c, SurfacePlane.Gamma);
            var map = new Dictionary<int, double>();
            for (int k = 0; k < r.Values.Length; k++) if (double.IsFinite(r.Values[k])) map[r.UsedGridIndices[k]] = r.Values[k];
            return map;
        }
        var va = metrics.ToDictionary(m => m, m => At(sA, m));
        var vb = metrics.ToDictionary(m => m, m => At(sB, m));
        var common = Enumerable.Range(0, grid.Count).Where(k => metrics.All(m => va[m].ContainsKey(k) && vb[m].ContainsKey(k))).ToList();

        var ds = new DataSet();
        var gridAxis = new Axis("gridPoint", [.. Enumerable.Range(0, common.Count).Select(i => (double)i)]);
        var rampAxis = new Axis("pinStep", [0, 1]);
        // The differences as a loadpull a surface reads: one load per common grid point, a drive-up of two equal values over a
        // ramp of PavlDbm, so a contour at constant PavlDbm 0.5 draws the difference itself.
        ds.Add("GammaLoad", new DataCube([gridAxis], [.. common.Select(k => grid[k])]));
        ds.Add("ZLoad", new DataCube([gridAxis], [.. common.Select(k => 50 * (1 + grid[k]) / (1 - grid[k]))]));
        ds.Add("PavlDbm", new DataCube([gridAxis, rampAxis], [.. common.SelectMany(_ => new[] { 0.0, 1.0 })]));
        foreach (string m in metrics)
            ds.Add(m, new DataCube([gridAxis, rampAxis], [.. common.SelectMany(k => new[] { Diff(m, va[m][k], vb[m][k]), Diff(m, va[m][k], vb[m][k]) })]));
        ds.Add("__Freq", new DataCube([new Axis("freq", [f0], "Hz")], [f0]));
        var groups = new Dictionary<string, DataSet>(StringComparer.Ordinal) { [ModelGroup(g, true)] = Trim(lpA), [ModelGroup(g, false)] = Trim(lpB) };
        var sweepLines = new List<string>();
        var sweepRows = new List<IReadOnlyList<string>>();
        var sweepDs = new DataSet();
        groups[SweepGroup(g)] = sweepDs;
        foreach (var (tag, sw) in new[] { ("A", swA), ("B", swB) })
        {
            // The load's drive-up, to its last converged step, as 1-D cubes over the step: Pin, Pout, Gt, DE, PAE, AM–PM.
            // The converged steps of the drive-up, without the small-signal tickle the sweep starts from (far below the ramp,
            // it would stretch the power axis by tens of dB).
            var conv = sw["Converged"].RealValues;
            var tickle = sw.Contains("IsTickle") ? sw["IsTickle"].RealValues : new double[conv.Length];
            int last = Array.FindLastIndex(conv, v => v == 1);
            int[] keep = [.. Enumerable.Range(0, last + 1).Where(k => conv[k] == 1 && tickle[k] != 1)];
            int len = keep.Length;
            double[] Take(string cube) { var v = sw[cube].RealValues; return [.. keep.Select(k => v[k])]; }
            var step = new Axis("Pin", Take("PavlDbm"), "dBm");
            foreach (var (q, cube) in SweepCubes)
                sweepDs.Add($"{q}.{tag}", new DataCube([step], Take(cube)));
            double[] pout = Take("Pout_dBm"), gt = Take("Gt_dB"), de = Take("Efficiency");
            sweepLines.Add(len == 0 ? $"{tag}: the power sweep did not converge at the class load" :
                $"{tag}: small-signal Gt {G(gt[0])} dB; Pout max {G(pout.Max())} dBm, DE max {G(de.Max())} %, " +
                $"{G(gt.Max() - gt[^1])} dB compression at the last step ({G(step.Values[^1])} dBm available)");
            sweepRows.Add(len == 0 ? [tag, "did not converge", "—", "—", "—", "—"]
                : [tag, G(gt[0]), G(pout.Max()), G(de.Max()), G(gt.Max() - gt[^1]), G(step.Values[^1])]);
        }

        // The optimum loads and the class load, each model at each.
        var mxpA = sA.MaxPower(0, c, SurfacePlane.Gamma)?.Interpolated; var mxpB = sB.MaxPower(0, c, SurfacePlane.Gamma)?.Interpolated;
        var mxeA = sA.MaxEfficiency(0, c, SurfacePlane.Gamma)?.Interpolated; var mxeB = sB.MaxEfficiency(0, c, SurfacePlane.Gamma)?.Interpolated;
        double M(LoadpullSurface s, string m, Complex? at) => at is { } x ? s.MetricAtCoord(0, m, x, c, SurfacePlane.Gamma) : double.NaN;
        string[] headers = ["Load", "Model", "ZL (Ω)", "Pout (dBm)", "DE (%)", "PAE (%)", "Gt (dB)", "AM–PM (°)"];
        IReadOnlyList<string> Row(string what, string model, LoadpullSurface s, Complex? at) =>
            [what, model, at is { } x ? Zs(50 * (1 + x) / (1 - x)) : "—", .. new[] { "Pout_dBm", "Efficiency", "PAE", "Gt_dB", "AMPM_deg" }.Select(m => F(M(s, m, at)))];
        IReadOnlyList<string> DeltaRow(string what, Complex? at) =>
            [what, "Δ A − B", "", .. new[] { "Pout_dBm", "Efficiency", "PAE", "Gt_dB", "AMPM_deg" }.Select(m => F(Diff(m, M(sA, m, at), M(sB, m, at))))];
        var tables = new List<ReportTable>
        {
            new($"{label}: at the class load, P-{G(o.Compression)}dB", headers,
                [Row("class", "A", sA, g1), Row("class", "B", sB, g1), DeltaRow("class", g1)]),
            new($"{label}: the maximum-power loads (MXP), P-{G(o.Compression)}dB" + Vswr(mxpA, mxpB), headers,
                [Row("MXP of A", "A", sA, mxpA), Row("MXP of B", "B", sB, mxpB), Row("MXP of A", "B", sB, mxpA), DeltaRow("MXP of A", mxpA)]),
            new($"{label}: the maximum-efficiency loads (MXE), P-{G(o.Compression)}dB" + Vswr(mxeA, mxeB), headers,
                [Row("MXE of A", "A", sA, mxeA), Row("MXE of B", "B", sB, mxeB), Row("MXE of A", "B", sB, mxeA), DeltaRow("MXE of A", mxeA)]),
        };
        string[] ownLoad = [];
        if (other is not null && drainOther is not null && double.IsFinite(c22Other))
        {
            var own = ComposedClassLoads.ExtrinsicLoads(cls, ropt, f0, c22Other, drainOther, []);
            ownLoad = [$"{label}: {(other == a ? nameA : nameB)} would put the class load at {Zs(own[0])} Ω (C22 {G(c22Other * 1e15)} fF), {(reference == a ? nameA : nameB)} at " +
                       $"{Zs(loads[0])} Ω (C22 {G(c22Ref * 1e15)} fF): VSWR {G(RfCore.RfHelpers.VswrFromZ(loads[0], own[0]))} between them"];
        }

        // Grades: the differences at the class load and at A's MXP, and how far apart the two MXP loads are.
        var tol = a.Tol;
        Grade Band(double x, double limit) => !double.IsFinite(x) ? Grade.Red : Math.Abs(x) <= limit ? Grade.Green : Math.Abs(x) <= 2 * limit ? Grade.Yellow : Grade.Red;
        var scores = new List<ScoreRow>();
        void Score(string test, Complex? at)
        {
            double dp = M(sA, "Pout_dBm", at) - M(sB, "Pout_dBm", at), de = M(sA, "Efficiency", at) - M(sB, "Efficiency", at);
            double dg = M(sA, "Gt_dB", at) - M(sB, "Gt_dB", at), dam = Diff("AMPM_deg", M(sA, "AMPM_deg", at), M(sB, "AMPM_deg", at));
            var grade = new[] { Band(dp, tol.PowerDb), Band(de, tol.EfficiencyPoints), Band(dg, tol.PowerDb), Band(dam, tol.AmPmDegrees) }.Max();
            scores.Add(new ScoreRow(label, test, $"ΔPout {F(dp)} dB · ΔDE {F(de)} pp · ΔGt {F(dg)} dB · ΔAM–PM {F(dam)}°", grade,
                                    grade switch
                                    {
                                        Grade.Green => "The two models predict the same performance here, within tolerance.",
                                        Grade.Yellow => "The models differ here by up to twice the tolerance.",
                                        _ => "The models predict different performance here (or one did not reach the compression).",
                                    }));
        }
        Score("Δ at the class load", g1);
        Score("Δ at A's maximum-power load", mxpA);
        if (mxpA is { } pa && mxpB is { } pb)
        {
            double vs = RfCore.RfHelpers.VswrFromGamma(pa, pb);
            var grade = vs <= tol.ImpedanceVswr ? Grade.Green : vs <= 2 * tol.ImpedanceVswr - 1 ? Grade.Yellow : Grade.Red;
            scores.Add(new ScoreRow(label, "MXP loads", $"VSWR {G(vs)} between A's and B's maximum-power loads", grade, Meaning(grade, "maximum-power load")));
        }

        string Range(string m) => common.Count == 0 ? "—" :
            $"{F(common.Min(k => Diff(m, va[m][k], vb[m][k])))} … {F(common.Max(k => Diff(m, va[m][k], vb[m][k])))}";
        var lines = new List<string>
        {
            $"{label}: Δ (A − B) over the {common.Count} loads both reached P-{G(o.Compression)}dB — Pout {Range("Pout_dBm")} dB, " +
            $"DE {Range("Efficiency")} pp, Gt {Range("Gt_dB")} dB, AM–PM {Range("AMPM_deg")}°",
        };
        // The input impedance over the drive-up: the VSWR between the two models' Zin at each drive level both reached.
        {
            double[] pinA = sweepDs["Pin.A"].RealValues, pinB = sweepDs["Pin.B"].RealValues;
            var steps = pinA.Select((p, i) => (p, i, j: Array.FindIndex(pinB, q => Math.Abs(q - p) < 1e-9))).Where(x => x.j >= 0).ToArray();
            if (steps.Length > 0)
            {
                Complex Z(string tag, int k) => new(sweepDs[$"ZinRe.{tag}"].RealValues[k], sweepDs[$"ZinIm.{tag}"].RealValues[k]);
                double[] v = [.. steps.Select(x => RfCore.RfHelpers.VswrFromZ(Z("A", x.i), Z("B", x.j)))];
                sweepDs.Add("ZinVSWR.AB", new DataCube([new Axis("Pin", [.. steps.Select(x => x.p)], "dBm")], v));
                var (f, l) = (steps[0], steps[^1]);
                sweepLines.Add($"Zin: at {G(f.p)} dBm A {Zs(Z("A", f.i))} Ω, B {Zs(Z("B", f.j))} Ω (VSWR {G(v[0])}); at {G(l.p)} dBm A {Zs(Z("A", l.i))} Ω, " +
                               $"B {Zs(Z("B", l.j))} Ω (VSWR {G(v[^1])}); largest VSWR over the drive-up {G(v.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Max())}");
            }
        }
        int firstSweep = lines.Count;
        lines.AddRange(sweepLines.Select(l => $"{label} power sweep at the class load, {l}"));
        lines.AddRange(ownLoad);
        lines.AddRange(notes.Select(n => $"{label}: {n}"));
        var (bandTable, bandOthers) = ModelValidationReport.BandNotes(label, notes);
        var resultTables = new List<ReportTable>
        {
            new($"{label}: power sweep at the class load", ["Model", "Small-signal Gt (dB)", "Pout max (dBm)", "DE max (%)",
                                                            "Compression at the last step (dB)", "Last step (dBm available)"], sweepRows),
        };
        if (bandTable is not null) resultTables.Add(bandTable);
        var resultNotes = new List<string> { lines[0] };
        resultNotes.AddRange(lines.Skip(firstSweep + 2).Take(sweepLines.Count - 2).Select(l => l));   // the Zin line
        resultNotes.AddRange(ownLoad);
        resultNotes.AddRange(bandOthers);
        int convA = lpA["StopCode"].RealValues.Count(x => x is 0 or 1), convB = lpB["StopCode"].RealValues.Count(x => x is 0 or 1);
        var conditions = new List<string>
        {
            $"{ModelValidation.GHz(f0)} GHz; Vds {G(vds)} V; A Vgs {G(vgsA)} V, Idq {Ma(idqA)}; B Vgs {G(vgsB)} V, Idq {Ma(idqB)}; R_opt {G(ropt)} Ω",
            reference is not null
                ? $"Class load: R_opt at {(reference == a ? nameA : nameB)}'s intrinsic drain, carried out through its network with C22 {G(c22Ref * 1e15)} fF"
                : "Class load: the class's intrinsic loads placed at the device plane (neither model has intrinsic access)",
            $"Load: {string.Join(", ", loads.Select((z, k) => $"{(k == 0 ? "f0" : $"{k + 1}f0")} {ModelValidation.Ohms(z)}"))}" +
            (loads.Length < h ? $", above {loads.Length}f0 short" : ""),
            $"Source: {ModelValidation.Terminations(zs, s2, h)}",
            $"Loadpull disc: {grid.Count} loads — {o.Rings} ring(s) × {o.Spokes} spoke(s) out to |Γ| {G(o.GammaRadius)} about the class load; " +
            $"each driven up from {G(o.PinStart)} dBm in {G(o.PinStep)} dB steps to {G(o.Compression)} dB compression of Gt, or to {G(o.PinMax)} dBm",
            $"Converged: A {convA} of {grid.Count} loads, B {convB}; {common.Count} reached the compression in both",
            $"Power sweep: both models at the class load {ModelValidation.Ohms(loads[0])} with the harmonics above, driven from {G(o.PinStart)} dBm in " +
            $"{G(o.PinStep)} dB steps to {G(o.Compression + SweepBeyondDb)} dB compression of Gt, or to {G(o.PinMax)} dBm",
        };
        return new ReportSection(label, ds, lines, files)
        {
            Conditions = conditions, Scores = scores, Tables = tables, Groups = groups,
            ResultTables = resultTables, ResultNotes = resultNotes,
            TableNotes = [$"ZL_2f0 = {ModelValidation.Ohms(loads.Length > 1 ? loads[1] : 0)}" + (loads.Length > 2 ? $", ZL_3f0 = {ModelValidation.Ohms(loads[2])}" : "")],
        };
    }

    /// <summary>How far past the loadpull's compression a class's power sweep is driven, dB.</summary>
    internal const double SweepBeyondDb = 3;

    /// <summary>The data group holding a class's power sweep at the class load: <c>&lt;group&gt;_Sweep</c>.</summary>
    public static string SweepGroup(string g) => $"{g}_Sweep";

    /// <summary>A power sweep's quantities, each a 1-D cube <c>&lt;q&gt;.&lt;A|B&gt;</c> over Pin in its sweep group, and the
    /// loadpull cube it is read from.</summary>
    public static readonly IReadOnlyList<(string Q, string Cube)> SweepCubes =
        [("Pin", "PavlDbm"), ("Pout", "Pout_dBm"), ("Gt", "Gt_dB"), ("DE", "Efficiency"), ("PAE", "PAE"), ("AMPM", "AMPM_deg"),
         ("ZinRe", "Zin_real"), ("ZinIm", "Zin_imag")];

    /// <summary>A model's drain current at a bias, from the DC bench validation uses; NaN when it does not solve.</summary>
    private static double Idq(ModelValidation.Context c, double vgs, double vds, double t)
    {
        try
        {
            var (lib, tb) = new Core.Netlist.CnlReader().Read(ValidationBench.Dc("compare", c.Device(false, "g", "d"), t, vgs, vds));
            using var nl = new Core.Elaboration.Elaborator(lib).Elaborate(tb);
            var r = NonlinearDcEngine.Run(nl, HbCircuitRun.Settings());
            return r.Converged ? Math.Abs(r.ProbeCurrents["IPD"]) : double.NaN;
        }
        catch (Exception ex) when (ex is ModelingException or InvalidOperationException or ArgumentException or KeyNotFoundException) { return double.NaN; }
    }

    /// <summary>The gate voltage at which a model draws <paramref name="target"/> at <paramref name="vds"/>: bracketed outward
    /// from <paramref name="start"/>, then bisected.</summary>
    private static double VgsFor(ModelValidation.Context c, double target, double vds, double t, double start)
    {
        double lo = start, hi = start, step = 0.05;
        double fLo = Idq(c, lo, vds, t) - target, fHi = fLo;
        for (int k = 0; k < 40 && !(fLo <= 0 && fHi >= 0); k++)
        {
            if (!(fLo <= 0)) { lo -= step; fLo = Idq(c, lo, vds, t) - target; }
            if (!(fHi >= 0)) { hi += step; fHi = Idq(c, hi, vds, t) - target; }
            step *= 1.5;
        }
        if (!(fLo <= 0 && fHi >= 0))
            throw new ModelingException(StepName, $"{Name(c)} draws no {Ma(target)} at Vds {G(vds)} V between Vgs {G(lo)} and {G(hi)} V.");
        for (int k = 0; k < 40 && hi - lo > 1e-5; k++)
        {
            double mid = 0.5 * (lo + hi);
            if (Idq(c, mid, vds, t) - target <= 0) lo = mid; else hi = mid;
        }
        return 0.5 * (lo + hi);
    }

    private static string Ma(double amps) => double.IsFinite(amps) ? $"{G(amps * 1e3)} mA" : "—";

    /// <summary>A loadpull without its private cubes, as a surface and the display read it.</summary>
    private static DataSet Trim(DataSet lp)
    {
        var ds = new DataSet();
        foreach (var (name, cube) in lp.Cubes)
            if (!name.StartsWith("__", StringComparison.Ordinal) || name == "__Freq") ds.Add(name, cube);
        return ds;
    }

    private static string Vswr(Complex? a, Complex? b) =>
        a is { } x && b is { } y ? $" · VSWR {G(RfCore.RfHelpers.VswrFromGamma(x, y))} between A's and B's" : "";

    /// <summary>A − B; a phase difference wrapped into (−180°, 180°], since one model's AM–PM may have crossed ±180° where
    /// the other's did not.</summary>
    internal static double Diff(string metric, double a, double b)
    {
        double d = a - b;
        if (metric != "AMPM_deg" || !double.IsFinite(d)) return d;
        d = Math.IEEERemainder(d, 360);
        return d == -180 ? 180 : d;
    }

    private static string F(double v) => double.IsFinite(v) ? G(v) : "—";
    private static string G(double v) => ModelValidation.G(v);
    private static string Zs(Complex z) => $"{G(z.Real)}{(z.Imaginary < 0 ? "−" : "+")}j{G(Math.Abs(z.Imaginary))}";
}
