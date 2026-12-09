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
//  frequency, bias and size, unless the options state them; the data
//  itself is not compared with here.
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

public static class ModelComparison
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
    /// both at that size; by default the large-signal measurement's.
    /// </summary>
    public static ModelReport Generate(string cmcPath, string modelA, string modelB, ReportOptions? options = null,
                                       DeviceSize? size = null, RunControl? rc = null)
    {
        cmcPath = Path.GetFullPath(cmcPath);
        var doc = CmcFile.Read(cmcPath);
        options ??= ReportOptions.Default;
        var o = options;
        var (pathA, data, work) = ModelValidation.Prepare(cmcPath, doc, modelA, rc);
        string pathB = Path.GetFullPath(modelB);
        if (!File.Exists(pathB) && !Directory.Exists(pathB)) throw new ModelingException(StepName, $"'{modelB}' does not exist.");

        ModelValidation.Context Ctx(string p, DeviceSize? at)
        {
            var part = Directory.Exists(p) ? ValidationPart.Open(p) : null;
            return new ModelValidation.Context(cmcPath, doc, data, p, part is null ? CmodelFile.Read(p) : null,
                                               ValidationSettings.Default with { MaxHarmonic = o.MaxHarmonic }, work, rc) { Part = part, At = at };
        }

        // The size: stated, else the large-signal measurement's, else the document's base size.
        var probe = Ctx(pathA, null);
        var measuredSet = MeasuredSet(doc);
        size ??= measuredSet is { } ms ? DeviceSizes.Of(doc, ms) : null;
        size ??= DeviceSizes.Base(doc);
        var a = Ctx(pathA, size);
        var b = Ctx(pathB, size);
        string nameA = Name(a), nameB = Name(b);
        if (nameA == nameB) { nameA += " (A)"; nameB += " (B)"; }

        // The reference: the first model with intrinsic access sets the class loads both models see.
        var reference = a.Composed is not null ? a : b.Composed is not null ? b : null;
        double t = reference?.Model.Temperature.Mode == TemperatureMode.Single ? reference.Model.Temperature.T0 : 25;

        var basis = new List<string>();
        var (f0, vds, vgsA, vgsB, zs) = Conditions(o, a, b, t, basis, rc);
        double imax = ModelValidationReport.DataImax(doc, data) * (size is { } z && DeviceSizes.Base(doc) is { } bz ? DeviceSizes.Ratio(z, bz) : 1.0);
        double ropt = o.RoptOhms ?? (imax > 0 ? 2 * 0.9 * vds / imax : 50);
        basis.Add(o.RoptOhms is null
            ? $"R_opt: {G(ropt)} Ω = 2 × 0.9 Vds / Imax, Imax {G(imax * 1e3)} mA the I–V data's largest current at this size"
            : $"R_opt: {G(ropt)} Ω, as stated");
        zs ??= reference is not null ? ModelValidationReport.InputMatch(reference, f0, reference == a ? vgsA : vgsB, vds, ropt, t) : 50;
        basis.Add(o.SourceZ is null ? $"Source: {Zs(zs.Value)} Ω, the conjugate of {(reference is null ? "50 Ω" : Name(reference) + "'s input")} at the bias with R_opt on the drain"
                                    : $"Source: {Zs(zs.Value)} Ω, as stated");
        if (size is not null) basis.Add($"Size: {size}" + (measuredSet is not null && o.Vgs is null ? $", as '{measuredSet.Name}' was measured" : ""));

        var sections = new List<ReportSection>
        {
            new("Conditions", new DataSet(), [$"A: {nameA} — {Describe(a)}", $"B: {nameB} — {Describe(b)}", .. basis], new Dictionary<string, string>()),
        };
        rc?.ThrowIfCancellationRequested();
        sections.Add(SParams(a, b, nameA, nameB, f0, vgsA, vgsB, vds, t, o));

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
                                   f0, vgsA, vgsB, vds, ropt, zs.Value, t, o));
            }
        }

        var card = new ReportCard
        {
            Model = $"A {nameA} against B {nameB}", Comparison = true,
            Document = Path.GetFileName(cmcPath),
            Scores = [.. sections.SelectMany(s => s.Scores)],
            Validity =
            [
                "A model compared with another model, not with measurement: the grades say how closely the two agree, against the " +
                "validation's own tolerances (Pout and Gt 0.5 dB, drain efficiency 3 points, AM–PM 5°, a load VSWR 1.5).",
                reference is null
                    ? "Neither model has intrinsic access, so the class loads are the classes' intrinsic loads placed at the device plane."
                    : $"The class loads are defined at {Name(reference)}'s intrinsic drain and carried out through its network; both models see them.",
                other?.Composed is not null ? "Both models have intrinsic access: each class table compares where each would put the class load."
                                            : "Where each model would put a class load is not compared: one model is a part placed by its own netlist.",
            ],
            Methods = [$"A: {nameA}", $"B: {nameB}", "Δ = A − B at each load both models drove to the compression."],
            Simulation = [$"Harmonic balance: {ValidationBench.HbText(o.MaxHarmonic)}", "S-parameters at the bias, 50 Ω ports."],
            Sections = [.. sections.Select(s => new SectionText(s.Name, s.Conditions, s.Lines, [.. s.Files.Keys])
                            { Tables = s.Tables, TableNotes = s.TableNotes, TablesSummarise = s.TablesSummarise })],
        };
        return new ModelReport(pathA, sections) { Card = card };
    }

    /// <summary>Where a comparison's folder goes by default: <c>&lt;A&gt;-vs-&lt;B&gt;</c> beside the document.</summary>
    public static string DefaultFolder(string cmcPath, string modelA, string modelB) =>
        Path.Combine(Path.GetDirectoryName(Path.GetFullPath(cmcPath))!,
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
        var ma = o.Vgs is null || o.Vds is null || o.FrequencyHz is null ? ModelValidation.MeasuredPaConditions(a) : null;
        var mb = o.Vgs is null && ma is not null ? ModelValidation.MeasuredPaConditions(b) : null;
        double f0 = o.FrequencyHz ?? ma?.C.FrequencyHz
                    ?? throw new ModelingException(StepName, "no large-signal measurement states a frequency: give one with --freq.");
        double vds = o.Vds ?? ma?.C.Vds ?? throw new ModelingException(StepName, "no large-signal measurement states a bias: give one with --bias vgs,vds.");
        double vgsA, vgsB;
        if (o.Vgs is { } v) { vgsA = vgsB = v; basis.Add($"Bias: Vgs {G(v)} V, Vds {G(vds)} V, as stated"); }
        else if (ma is { C.Vgs: { } va } && mb is { C.Vgs: { } vb })
        {
            vgsA = va; vgsB = vb;
            basis.Add(ma.Value.C.IdQuiescent is { } iq
                ? $"Bias: as measured in '{ma.Value.Set}' — Vds {G(vds)} V, Idq {G(iq * 1e3)} mA: A draws it at Vgs {G(va)} V, B at Vgs {G(vb)} V"
                : $"Bias: as measured in '{ma.Value.Set}' — Vgs {G(va)} V, Vds {G(vds)} V");
        }
        else throw new ModelingException(StepName, "no large-signal measurement states a gate bias: give one with --bias vgs,vds.");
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

    // ── S-parameters ─────────────────────────────────────────────────────────

    private static ReportSection SParams(ModelValidation.Context a, ModelValidation.Context b, string nameA, string nameB,
                                         double f0, double vgsA, double vgsB, double vds, double t, ReportOptions o)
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
        double[] v11 = new double[f.Length], v22 = new double[f.Length], d21 = new double[f.Length];
        for (int k = 0; k < f.Length; k++)
        {
            v11[k] = RfCore.RfHelpers.VswrFromGamma(sa[k, 0, 0], sb[k, 0, 0]);
            v22[k] = RfCore.RfHelpers.VswrFromGamma(sa[k, 1, 1], sb[k, 1, 1]);
            d21[k] = Complex.Abs(sa[k, 1, 0] - sb[k, 1, 0]);
        }
        foreach (var (tag, s) in new[] { ("A", sa), ("B", sb) })
            foreach (var (n, i, j) in new[] { ("S11", 0, 0), ("S21", 1, 0), ("S12", 0, 1), ("S22", 1, 1) })
                ds.Add($"{n}.{tag}", new DataCube([axis], [.. Enumerable.Range(0, f.Length).Select(k => s[k, i, j])]));
        ds.Add("VSWR_S11", new DataCube([axis], v11));
        ds.Add("VSWR_S22", new DataCube([axis], v22));
        ds.Add("dS21", new DataCube([axis], d21));
        double Med(double[] x) => x.Where(double.IsFinite).Order().ElementAtOrDefault(x.Count(double.IsFinite) / 2);
        double at = f.Select((x, k) => (Math.Abs(x - f0), k)).Min().k;
        int k0 = (int)at;
        string line = $"S at the bias, {ModelValidation.GHz(lo)}–{ModelValidation.GHz(hi)} GHz: VSWR between the models' S11 median {G(Med(v11))}, " +
                      $"max {G(v11.Max())}; S22 median {G(Med(v22))}, max {G(v22.Max())}; |ΔS21| median {G(Med(d21))}, max {G(d21.Max())}. " +
                      $"At {ModelValidation.GHz(f0)} GHz: VSWR S11 {G(v11[k0])}, S22 {G(v22[k0])}, |S21| A {G(20 * Math.Log10(Complex.Abs(sa[k0, 1, 0])))} dB, " +
                      $"B {G(20 * Math.Log10(Complex.Abs(sb[k0, 1, 0])))} dB";
        double vt = a.Tol.ImpedanceVswr;
        Grade Band(double x) => x <= vt ? Grade.Green : x <= 2 * vt - 1 ? Grade.Yellow : Grade.Red;
        var scores = new List<ScoreRow>
        {
            new("S", "S11 agreement", $"VSWR between the models median {G(Med(v11))}, at f0 {G(v11[k0])}", Band(Med(v11)), Meaning(Band(Med(v11)), "input match")),
            new("S", "S22 agreement", $"VSWR between the models median {G(Med(v22))}, at f0 {G(v22[k0])}", Band(Med(v22)), Meaning(Band(Med(v22)), "output match")),
        };
        return new ReportSection("S", ds, [line], new Dictionary<string, string>())
        {
            Conditions = [$"Bias: A Vgs {G(vgsA)} V, B Vgs {G(vgsB)} V, Vds {G(vds)} V; 101 frequencies {ModelValidation.GHz(lo)}–{ModelValidation.GHz(hi)} GHz, 50 Ω ports",
                          $"VSWR between the two answers: s = (z₂ − z₁)/(z₂ + z₁*), (1 + |s|)/(1 − |s|) — 1 where they agree"],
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
                                       double f0, double vgsA, double vgsB, double vds, double ropt, Complex zs, double t, ReportOptions o)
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
            ownLoad = [$"{label}: {Name(other)} would put the class load at {Zs(own[0])} Ω (C22 {G(c22Other * 1e15)} fF), {Name(reference!)} at " +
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
        lines.AddRange(ownLoad);
        lines.AddRange(notes.Select(n => $"{label}: {n}"));
        int convA = lpA["StopCode"].RealValues.Count(x => x is 0 or 1), convB = lpB["StopCode"].RealValues.Count(x => x is 0 or 1);
        var conditions = new List<string>
        {
            $"{ModelValidation.GHz(f0)} GHz; Vds {G(vds)} V; Vgs A {G(vgsA)} V, B {G(vgsB)} V; R_opt {G(ropt)} Ω",
            reference is not null
                ? $"Class load: R_opt at {Name(reference)}'s intrinsic drain, carried out through its network with C22 {G(c22Ref * 1e15)} fF"
                : "Class load: the class's intrinsic loads placed at the device plane (neither model has intrinsic access)",
            $"Load: {string.Join(", ", loads.Select((z, k) => $"{(k == 0 ? "f0" : $"{k + 1}f0")} {ModelValidation.Ohms(z)}"))}" +
            (loads.Length < h ? $", above {loads.Length}f0 short" : ""),
            $"Source: {ModelValidation.Terminations(zs, s2, h)}",
            $"Loadpull disc: {grid.Count} loads — {o.Rings} ring(s) × {o.Spokes} spoke(s) out to |Γ| {G(o.GammaRadius)} about the class load; " +
            $"each driven up from {G(o.PinStart)} dBm in {G(o.PinStep)} dB steps to {G(o.Compression)} dB compression of Gt, or to {G(o.PinMax)} dBm",
            $"Converged: A {convA} of {grid.Count} loads, B {convB}; {common.Count} reached the compression in both",
        };
        return new ReportSection(label, ds, lines, files)
        {
            Conditions = conditions, Scores = scores, Tables = tables, Groups = groups,
            TableNotes = [$"ZL_2f0 = {ModelValidation.Ohms(loads.Length > 1 ? loads[1] : 0)}" + (loads.Length > 2 ? $", ZL_3f0 = {ModelValidation.Ohms(loads[2])}" : "")],
        };
    }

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
