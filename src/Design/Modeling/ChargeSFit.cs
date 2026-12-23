// The charge step's S-parameter objective (brief-mc-cg-common-gate-data R-mccg-5).
//
// The extraction converts a set measured common gate to common source before it reads capacitances from it. Behind a
// large gate-bias resistor that conversion is a small difference of large numbers: the gate floats at RF, the two-port
// holds the drain–source capacitance and little else, and the "measured" Cgs and Cgd that come out are the measurement's
// noise (Cgs = −Cgd, or capacitances falling as 1/f). No extraction recovers what the data does not hold.
//
// So for a common-gate set the charges are fitted the other way round, as the brief's rule says: the MODEL is converted,
// never the data. At each S point the model's intrinsic two-port — the fitted currents' conductances, which no charge
// parameter moves, plus jω times the charges' derivatives — is embedded in the extrinsic network, converted to the set's
// configuration through the indefinite admittance matrix, and compared with the pad-de-embedded S as measured, at every
// frequency. A template's form and its shared parameters (one gate–drain junction in Qg and Qd) supply what the data
// cannot: the fit has only to match what the measurement does see.
//
// Engaged when the charges are both equations and a chosen set was measured otherwise than common source; every chosen
// S set then takes part, each in its own configuration. A set fitted the old way is unchanged.

using System.Globalization;
using System.Numerics;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Expressions;
using CircuitRF.Engine;
using CircuitRF.Engine.Modeling;
using CircuitRF.Engine.Optimization;
using RfCore.Data;

namespace CircuitRF.Design.Modeling;

internal static class ChargeSFit
{
    /// <summary>One S point: the intrinsic bias the charges are read at (the image's, when the core takes one), the core's
    /// conductances there, and the measurement as measured, pads off.</summary>
    private sealed record Point(double Vgs, double Vds, bool Image, double[] G, double[] F, C2[] S, double Z0,
                                NetworkBlocks[]? Blocks, MeasuredConfiguration As)
    {
        /// <summary>The point's periphery ratio N·W / (N0·W0) in a document over several sizes (MC-FAM R-mcfam-6): the base
        /// core's conductances and capacitances, times this, are the device's at its own size. 1 at the base.</summary>
        public double Ratio { get; init; } = 1;
        /// <summary>What a transit time adds to C21 and C22 here; zero without one.</summary>
        public (double C21, double C22) Late { get; init; }
    }

    /// <summary>Whether the step fits the charges to S as measured: both are equations, no drift decomposition, and a chosen
    /// set was measured in another configuration than common source.</summary>
    public static bool Applies(CmcDocument doc, IntrinsicResult intrinsic, ChargeFitSettings settings) =>
        settings.Drift is null && settings.Typed is null
        && settings.Qg.Method == ChargeMethod.Equation && settings.Qd.Method == ChargeMethod.Equation
        && ChargeFit.Chosen(doc, intrinsic, settings).Any(s => s.Conditions.MeasuredAs != MeasuredConfiguration.CommonSource);

    /// <summary>
    /// Refits <paramref name="seeded"/>'s equation charges to the chosen sets' S as measured. The extracted-capacitance fit
    /// is one start; the template's start at the measured two-port's capacitance scale, searched globally, is the other;
    /// the better wins. The report says what was compared and how close each start came.
    /// </summary>
    public static ChargeFitResult Refine(string cmcPath, CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data,
                                         IntrinsicResult intrinsic, ChargeFitResult seeded, CurrentFitResult current,
                                         RunControl? rc)
    {
        var settings = seeded.Settings;
        // The starting fit's own error lines are replaced by the refit's, below.
        var report = seeded.Record.Report.Where(l => !ChargeFitRecord.Capacitances.Any(c => l.StartsWith($"{c}: RMS error", StringComparison.Ordinal))).ToList();
        var chosen = ChargeFit.Chosen(doc, intrinsic, settings);
        var extracted = ChargeFit.Gather(doc, data, intrinsic, settings, []);
        if (settings.Transit is { } transit) extracted = ChargeFit.WithoutTransit(extracted, transit, current);
        double t = extracted.TemperatureC;
        var points = Points(cmcPath, doc, data, intrinsic, chosen, current, settings.Transit, t, rc);
        if (points.Count == 0) throw new ModelingException(ChargeFit.StepName, "no chosen set holds S at an intrinsic point to fit the charges to.");

        // The parameters: Qg's, then Qd's not already named — a name the two share (the gate–drain junction) is one value.
        double scale = CapacitanceScale(points);
        double[] pv = [.. points.Select(p => p.Vgs)], pd = [.. points.Select(p => p.Vds)];
        double[] flat = [.. points.Select(_ => scale)];
        var atScale = new ChargeTemplateData(pv, pd, flat, flat);
        var (qgExpr, qgFromData) = Definition("Qg", true, settings.Qg, extracted);
        var (qdExpr, qdFromData) = Definition("Qd", false, settings.Qd, extracted);
        var (_, qgFromScale) = Definition("Qg", true, settings.Qg, atScale);
        var (_, qdFromScale) = Definition("Qd", false, settings.Qd, atScale);
        var fromData = Merge(qgFromData, qdFromData);
        var fromScale = Merge(qgFromScale, qdFromScale);
        var parameters = fromData.Select((p, i) => p.Lock ? p : p with
        {
            Min = Math.Min(p.Min, fromScale[i].Min),
            Max = Math.Max(p.Max, fromScale[i].Max),
        }).ToList();
        var free = parameters.Where(p => !p.Lock).ToList();
        int maxFree = Dual.MaxN - 2;
        if (free.Count > maxFree)
            throw new ModelingException(ChargeFit.StepName, $"Qg and Qd have {free.Count} free parameters together; a fit to S takes at most {maxFree}.");
        if (free.Count == 0) throw new ModelingException(ChargeFit.StepName, "every charge parameter is locked; there is nothing to fit to S.");
        var coords = free.Select((p, i) => new FitCoordinate(i, p.Name, NetworkElementKind.Other, p.Min, p.Max,
                                                             p.Min > 0 && p.Max >= 100 * p.Min)).ToArray();
        var constants = parameters.Where(p => p.Lock).ToDictionary(p => p.Name, p => p.Start, StringComparer.Ordinal);
        string[] lanes = [ComposedCoreProgram.Vgs, ComposedCoreProgram.Vds, .. free.Select(p => p.Name)];
        var qg = Compile(qgExpr, lanes, constants);
        var qd = Compile(qdExpr, lanes, constants);
        int nRes = points.Sum(p => p.F.Length) * 8;
        double norm = 1 / Math.Sqrt(nRes / 8.0);

        double[] Residuals(double[] values)
        {
            var r = new double[nRes];
            Span<double> seeds = stackalloc double[lanes.Length];
            Span<double> gg = stackalloc double[lanes.Length];
            Span<double> gd = stackalloc double[lanes.Length];
            for (int j = 0; j < values.Length; j++) seeds[2 + j] = values[j];
            int i = 0;
            foreach (var p in points)
            {
                seeds[0] = p.Vgs;
                seeds[1] = p.Vds;
                qg.EvalDualInto(seeds, gg, ChargeFit.StepName);
                qd.EvalDualInto(seeds, gd, ChargeFit.StepName);
                for (int k = 0; k < p.F.Length; k++)
                {
                    var d = ModelS(p, k, gg[0], gg[1], gd[0] + p.Late.C21, gd[1] + p.Late.C22) - p.S[k];
                    foreach (var x in new[] { d.A, d.B, d.C, d.D })
                    {
                        r[i++] = norm * x.Real;
                        r[i++] = norm * x.Imaginary;
                    }
                }
            }
            foreach (double x in r) if (!double.IsFinite(x)) throw new ArithmeticException();
            return r;
        }

        var lsq = new BoxLeastSquares(coords, Residuals, new EvaluationCounter());
        double[] Start(IReadOnlyList<KeyValuePair<string, double>> v) =>
            [.. free.Select(p => Math.Clamp(v.Where(kv => kv.Key == p.Name).Select(kv => kv.Value).DefaultIfEmpty(p.Start).First(), p.Min, p.Max))];
        // Qg's value of a shared name first, as the parameters are merged.
        var startData = Start([.. seeded.Record.Qg.Parameters, .. seeded.Record.Qd.Parameters]);
        var startScale = Start([.. fromScale.Select(p => new KeyValuePair<string, double>(p.Name, p.Start))]);
        double before = lsq.Cost(startData);

        rc?.BeginStage("Fitting the charges to S", 0, "evaluation(s)");
        var polished = lsq.Polish(startData, lsq.All, rc);
        string algorithm = settings.Qg.Algorithm;
        Solved searched = algorithm == LevenbergMarquardt.AlgorithmId
            ? lsq.Polish(startScale, lsq.All, rc)
            : new Solved(lsq.MultiStart(startScale, Math.Max(1, settings.Restarts), settings.Seed, algorithm, 200 * free.Count, rc,
                                        "Charges to S, start").Values, 0);
        searched = searched with { Cost = lsq.Cost(searched.Free) };
        var best = polished.Cost <= searched.Cost ? polished : searched;

        var values = parameters.Select(p =>
        {
            int j = free.FindIndex(f => f.Name == p.Name);
            return new KeyValuePair<string, double>(p.Name, j < 0 ? p.Start : best.Free[j]);
        }).ToList();
        var anchor = seeded.Record.Anchor;
        Constituent Charge(string expression, IReadOnlyList<TemplateParameter> own)
        {
            var mine = values.Where(kv => own.Any(p => p.Name == kv.Key)).ToList();
            double q0 = EquationFit.Function(expression, mine, ChargeFit.StepName)(anchor.Vgs, anchor.Vds).F;
            return Constituent.Equation($"({expression})-Qanchor", ChargeFit.VoltageInputs, [.. mine.Select(kv => (kv.Key, kv.Value)), ("Qanchor", q0)]);
        }
        var qgC = Charge(qgExpr, qgFromData);
        var qdC = Charge(qdExpr, qdFromData);

        var sets = string.Join(", ", chosen.Where(s => data.TryGetValue(s.Name, out var nd) && nd.S is not null)
                                           .Select(s => $"{s.Name} ({TerminalConfiguration.Spelling(s.Conditions.MeasuredAs)})"));
        report.Add($"Qg, Qd: fitted to the S-parameters of {sets} as measured, the model converted into each set's configuration " +
                   $"through the network — {points.Count} point(s), RMS |ΔS| {G(Math.Sqrt(best.Cost / 4))} " +
                   $"(the capacitances' fit gave {G(Math.Sqrt(before / 4))}).");
        var shared = qgFromData.Select(p => p.Name).Intersect(qdFromData.Select(p => p.Name)).Where(n => !constants.ContainsKey(n)).ToList();
        if (shared.Count > 0) report.Add($"Qg and Qd share {string.Join(", ", shared)}: one value each.");
        report.Add("The C RMS errors below are against capacitances converted from those sets, which a gate behind a large " +
                   "resistor leaves to the measurement's noise; the S error above is the fit's measure.");

        var program = ComposedCoreProgram.Compile(ChargeFit.Model(qgC, qdC, new Dictionary<string, DataCube>(), current, t), "charge fit");
        var errors = ChargeFit.Errors(program, extracted);
        foreach (var (k, e) in errors) report.Add($"{k}: RMS error {G(100 * e.Relative)} % of its range.");
        var record = seeded.Record with { Qg = qgC, Qd = qdC, Errors = errors, Points = points.Count, Report = report };
        return new ChargeFitResult(settings, record, seeded.Arrays);
    }

    /// <summary>The model's S at point <paramref name="p"/>, frequency <paramref name="k"/>, from the charges' derivatives in
    /// the frame the core reads them in, in the set's own configuration.</summary>
    private static C2 ModelS(Point p, int k, double c11, double c12, double c21, double c22)
    {
        double w = 2 * Math.PI * p.F[k];
        var core = new C2(new Complex(p.G[0], w * c11), new Complex(p.G[1], w * c12),
                          new Complex(p.G[2], w * c21), new Complex(p.G[3], w * c22));
        if (p.Ratio != 1) core = new C2(core.A * p.Ratio, core.B * p.Ratio, core.C * p.Ratio, core.D * p.Ratio);
        // The image's common source is the device's common drain with ports gate and source.
        if (p.Image) core = TerminalConfiguration.Convert(core, MeasuredConfiguration.CommonDrain, MeasuredConfiguration.CommonSource);
        var ext = p.Blocks is { } b ? NetworkAlgebra.Embed(b[k].Aa, b[k].Ab, b[k].Ba, b[k].Bb, core) : core;
        if (p.As != MeasuredConfiguration.CommonSource) ext = TerminalConfiguration.Convert(ext, MeasuredConfiguration.CommonSource, p.As);
        return NetworkAlgebra.YToS(ext, p.Z0);
    }

    private static List<Point> Points(string cmcPath, CmcDocument doc, IReadOnlyDictionary<string, NormalisedData> data,
                                      IntrinsicResult intrinsic, IReadOnlyList<CmcDataSet> chosen, CurrentFitResult current,
                                      ChannelTransit? transit, double t, RunControl? rc)
    {
        string dir = Path.GetDirectoryName(Path.GetFullPath(cmcPath))!;
        var pads = PadDeembedding.Load(CmcExtrinsic.Pads(doc), dir);
        var net = CmcExtrinsic.Network(doc);
        var network = SixPinNetwork.Of(dir, doc);
        var resolved = network?.Values(net.Values);
        var values = network is { SizeParameters.Count: > 0 } ? resolved! : net.Values;
        // MC-FAM R-mcfam-6: over several sizes each point is the base core, times its periphery ratio, inside the network
        // taken to its size — the held-out size's points arrive Excluded and train nothing.
        var baseSize = DeviceSizes.Base(doc);
        var rules = DeviceSizes.Rules(net);
        var zero = Constituent.Equation("0", ChargeFit.VoltageInputs);
        var program = ComposedCoreProgram.Compile(ChargeFit.Model(zero, zero, new Dictionary<string, DataCube>(), current, t, transit: transit), "charge fit");
        bool exchange = program.Symmetry == DrainSourceSymmetry.Exchange;
        var blocks = new Dictionary<string, NetworkBlocks[]>(StringComparer.Ordinal);
        var list = new List<Point>();
        Span<double> seeds = stackalloc double[RuntimeEvaluator.MaxInputs];
        foreach (var set in chosen)
        {
            if (!data.TryGetValue(set.Name, out var nd) || nd.S is null || nd.Ports != 2) continue;
            if (!intrinsic.Sets.TryGetValue(set.Name, out var ds) || !ds.Contains("Vgsi")) continue;
            var measuredAs = set.Conditions.MeasuredAs;
            if (measuredAs == MeasuredConfiguration.CommonDrain) throw new ModelingException(set.Name, TerminalConfiguration.CommonDrainRefusal);
            var plane = set.Conditions.ReferencePlane ?? ReferencePlane.Probe;
            var d = plane is ReferencePlane.Instrument or ReferencePlane.Probe ? pads.Remove(nd, set.Name, rc) : nd;
            double[] f = d.FrequenciesHz!;
            double[] vgs = ds["Vgsi"].RealValues, vds = ds["Vdsi"].RealValues, ex = ds["Excluded"].RealValues;
            var sizes = DeviceSizes.SizesOf(ds, vgs.Length, baseSize);
            double[] ratios = DeviceSizes.Ratios(ds, vgs.Length);
            for (int p = 0; p < d.Count && p < vgs.Length; p++)
            {
                NetworkBlocks[]? nb = null;
                if (network is not null && plane != ReferencePlane.Intrinsic)
                {
                    bool atBase = baseSize is null || sizes[p].Same(baseSize);
                    string key = string.Join(",", f.Select(x => x.ToString("R", CultureInfo.InvariantCulture)))
                               + (atBase ? "" : " @" + sizes[p].Key);
                    if (!blocks.TryGetValue(key, out nb))
                        blocks[key] = nb = network.Blocks(f, atBase ? values : network.AtSize(resolved!, rules, sizes[p]), rc);
                }
                if (ex[p] != 0 || !double.IsFinite(vgs[p]) || !double.IsFinite(vds[p])) continue;
                bool image = exchange && vds[p] < 0;
                double vg = image ? vgs[p] - vds[p] : vgs[p], vd = image ? -vds[p] : vds[p];
                var g = new double[4];
                program.DcSeeds(vg, vd, t, seeds);
                program.SmallSignal(seeds[..program.Width], g);
                var (_, _, late21, late22) = ChargeFit.Capacitances(program, seeds);
                var s = new C2[f.Length];
                for (int k = 0; k < f.Length; k++)
                    s[k] = new C2(d.SAt(p, k, 0, 0), d.SAt(p, k, 0, 1), d.SAt(p, k, 1, 0), d.SAt(p, k, 1, 1));
                list.Add(new Point(vg, vd, image, g, f, s, d.Z0, nb, measuredAs) { Ratio = ratios[p], Late = (late21, late22) });
            }
        }
        return list;
    }

    /// <summary>The measured two-ports' capacitance scale: the median over points of the largest |Im Yij|/ω at the lowest
    /// frequency — where a template's capacitances start and how far their bounds reach when the extracted ones are noise.</summary>
    private static double CapacitanceScale(List<Point> points)
    {
        var each = points.Select(p =>
        {
            var y = NetworkAlgebra.SToY(p.S[0], p.Z0);
            return new[] { y.A, y.B, y.C, y.D }.Max(c => Math.Abs(c.Imaginary)) / (2 * Math.PI * p.F[0]);
        }).Where(double.IsFinite).OrderBy(x => x).ToList();
        return each.Count == 0 ? 1e-15 : Math.Max(each[each.Count / 2], 1e-18);
    }

    private static (string Expression, IReadOnlyList<TemplateParameter> Parameters) Definition(
        string name, bool gate, ChargeConstituentSettings s, ChargeData data) =>
        Definition(name, gate, s, new ChargeTemplateData([.. data.X.Select(p => p.Vgs)], [.. data.X.Select(p => p.Vds)],
                                                         gate ? data.C11 : data.C21, gate ? data.C12 : data.C22));

    private static (string Expression, IReadOnlyList<TemplateParameter> Parameters) Definition(
        string name, bool gate, ChargeConstituentSettings s, ChargeTemplateData d)
    {
        string expression;
        IReadOnlyList<TemplateParameter> parameters;
        if (s.Template is { } t)
        {
            var tpl = ChargeTemplates.Find(t)
                ?? throw new ModelingException(name, $"'{t}' is not a template here; the templates are {string.Join(", ", ChargeTemplates.Names)}.");
            (expression, parameters) = (tpl.Expression(gate), tpl.Parameters(gate, d));
        }
        else
        {
            expression = s.Expression ?? throw new ModelingException(name, $"a {name} equation names a template or an Expression.");
            parameters = [];
        }
        return (expression, CurrentFit.Overrides(name, parameters, s.Parameters));
    }

    private static List<TemplateParameter> Merge(IReadOnlyList<TemplateParameter> a, IReadOnlyList<TemplateParameter> b) =>
        [.. a, .. b.Where(p => a.All(q => q.Name != p.Name))];

    private static CompiledSddExpr Compile(string expression, IReadOnlyList<string> lanes, IReadOnlyDictionary<string, double> constants)
    {
        var ast = Parser.Parse(expression);
        // A lane the expression does not read stays a lane: its derivative is zero.
        return CompiledSddExpr.CompileNamed(ast, lanes, constants.Where(kv => AstWalker.CollectRefs(ast).Contains(kv.Key))
                                                                 .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal), ChargeFit.StepName);
    }

    private static string G(double v) => v.ToString("G3", CultureInfo.InvariantCulture);
}
