// The Noise step (brief NZ-4): measured noise parameters in, the core's drain temperature Td (and gate temperature Tg, when
// the data supports both) out, by bias. The model's own network is the de-embedding: every part of it is simulated, at the
// device's temperature, and what is left of the measured noise is what Tg and Td have to explain. The one fit a device
// modeller uses; no other kind of noise extraction.

using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.Core.Design;
using CircuitRF.Core.Devices.Composed;
using CircuitRF.Core.Elaboration;
using CircuitRF.Core.Netlist;
using CircuitRF.Engine;
using NumFlat;
using RfCore;
using RfCore.Data;
using ComposedNoise = CircuitRF.Core.Devices.Composed.ModelNoise;

namespace CircuitRF.Design.Modeling;

/// <summary>One measured noise data file and the bias it was taken at. A table names its biases per row and needs
/// neither. <see cref="Fingers"/> and <see cref="UnitWidth"/> (metres) name the size it was measured on, as a data set's
/// conditions do, for a model that scales: without them the bench places the model at its base periphery. <see cref="Id"/>,
/// amperes, is the drain current the file was measured at: with it, each model is biased at the gate voltage that draws it
/// at <see cref="Vds"/> (searched about <see cref="Vgs"/>), as an S comparison is, so a model whose threshold differs from
/// the device's is compared at the device's current rather than at its gate voltage.</summary>
public sealed record NoiseSource(string Path, double? Vgs = null, double? Vds = null, int? Fingers = null, double? UnitWidth = null,
                                 double? Id = null);

/// <summary>The step's settings: the measured files, and the ambient the device was measured at, °C.</summary>
public sealed record NoiseFitSettings(IReadOnlyList<NoiseSource> Sources, double AmbientC = 25.0)
{
    public static NoiseFitSettings Default { get; } = new([]);

    public JsonObject ToJson()
    {
        var a = new JsonArray();
        foreach (var s in Sources)
        {
            var o = new JsonObject { ["Path"] = s.Path };
            if (s.Vgs is { } g) o["Vgs"] = g;
            if (s.Vds is { } d) o["Vds"] = d;
            if (s.Fingers is { } n) o["Fingers"] = n;
            if (s.UnitWidth is { } w) o["UnitWidth"] = w;
            if (s.Id is { } id) o["Id"] = id;
            a.Add(o);
        }
        return new JsonObject { ["Sources"] = a, ["AmbientC"] = AmbientC };
    }

    public static NoiseFitSettings Parse(JsonNode node, string field)
    {
        var o = CmcExtrinsic.Obj(node, field);
        CmcExtrinsic.Only(o, field, ["Sources", "AmbientC"]);
        var list = new List<NoiseSource>();
        if (o["Sources"] is JsonArray a)
            foreach (var n in a)
            {
                var s = CmcExtrinsic.Obj(n!, $"{field}.Sources");
                CmcExtrinsic.Only(s, $"{field}.Sources", ["Path", "Vgs", "Vds", "Fingers", "UnitWidth", "Id"]);
                string path = s["Path"]?.GetValue<string>() ?? throw new CmcFormatException($"{field}.Sources.Path", "it is missing.");
                int? fingers = s["Fingers"]?.GetValue<int>();
                double? unit = s["UnitWidth"]?.GetValue<double>();
                if (fingers is < 1) throw new CmcFormatException($"{field}.Sources.Fingers", "it is a finger count, 1 or more.");
                if (unit is { } u && !(u > 0)) throw new CmcFormatException($"{field}.Sources.UnitWidth", "it is a width in metres, above 0.");
                if (fingers.HasValue != unit.HasValue)
                    throw new CmcFormatException($"{field}.Sources", $"'{path}' names one of Fingers and UnitWidth; a size is both.");
                double? vgs = s["Vgs"]?.GetValue<double>(), vds = s["Vds"]?.GetValue<double>(), id = s["Id"]?.GetValue<double>();
                if (id is { } i && (!double.IsFinite(i) || vgs is null || vds is null))
                    throw new CmcFormatException($"{field}.Sources.Id", $"'{path}': a drain current goes with the Vgs and Vds it is searched from.");
                list.Add(new NoiseSource(path, vgs, vds, fingers, unit, id));
            }
        return new NoiseFitSettings(list, o["AmbientC"]?.GetValue<double>() ?? 25.0);
    }
}

/// <summary>
/// One bias's fit: the temperatures, kelvin (<see cref="Tg"/> NaN when the data did not support fitting it, and the network's
/// <c>Ri</c> then stays at the device temperature), and the RMS differences between the measured and modelled noise
/// parameters over its frequencies — NFmin in dB, Γopt as a distance on 50 Ω, Rn relative.
/// </summary>
public sealed record NoiseBiasFit(double Vgs, double Vds, double Tg, double Td, int Points,
                                  double NfMinErrorDb, double GammaOptError, double RnError)
{
    /// <summary>The modelled noise parameters at each measured frequency, Γopt on 50 Ω — what the step plots against the
    /// measurement.</summary>
    public IReadOnlyList<(double Hz, TwoPortNoise Measured, TwoPortNoise Modelled)> Curves { get; init; } = [];

    /// <summary>The gate noise of an intrinsic resistance in series with Cgs, kelvin-ohms at the base periphery, or NaN when the
    /// data did not support it (<see cref="ComposedNoise.TgRi"/>).</summary>
    public double TgRi { get; init; } = double.NaN;

    /// <summary>The size the bias was fitted at, as its source names it; null at the model's base periphery.</summary>
    public int?    Fingers   { get; init; }
    /// <summary>Metres; set with <see cref="Fingers"/>.</summary>
    public double? UnitWidth { get; init; }

    /// <summary>The drain current the bias was matched to, amperes, or NaN when the model was placed at the stated gate
    /// voltage; <see cref="Vgs"/> is then the model's own gate voltage at that current.</summary>
    public double Id { get; init; } = double.NaN;

    /// <summary><c>6x40 µm</c>, or empty at the base periphery.</summary>
    public string Size => Fingers is { } n && UnitWidth is { } w
        ? string.Create(CultureInfo.InvariantCulture, $"{n}x{w * 1e6:G4} µm") : "";
}

/// <summary>The step's record: one fit per bias.</summary>
public sealed record NoiseFitRecord(IReadOnlyList<NoiseBiasFit> Biases)
{
    public bool FittedTg => Biases.Count > 0 && Biases.All(b => double.IsFinite(b.Tg));

    public IReadOnlyList<string> Report => [.. Biases.Select(b => string.Create(CultureInfo.InvariantCulture,
        $"noise {(b.Size.Length > 0 ? $"on {b.Size} " : "")}at {(double.IsFinite(b.Id) ? $"Id {1e3 * b.Id:G4} mA (Vgs {b.Vgs:G4} V)" : $"Vgs {b.Vgs:G4} V")}, Vds {b.Vds:G4} V: {(double.IsFinite(b.Tg) ? $"Tg {b.Tg:G5} K, " : "")}" +
        $"{(double.IsFinite(b.TgRi) ? $"TgRi {b.TgRi:G4} K·Ω, " : "")}Td {b.Td:G5} K; " +
        $"NFmin {b.NfMinErrorDb:G3} dB, Γopt {b.GammaOptError:G3}, Rn {100 * b.RnError:G3}% RMS over {b.Points} point(s)."))];

    public JsonObject ToJson()
    {
        var a = new JsonArray();
        foreach (var b in Biases)
        {
            var o = new JsonObject { ["Vgs"] = b.Vgs, ["Vds"] = b.Vds, ["Td"] = b.Td, ["Points"] = b.Points,
                                     ["NFminError"] = b.NfMinErrorDb, ["GammaOptError"] = b.GammaOptError, ["RnError"] = b.RnError };
            if (double.IsFinite(b.Tg)) o["Tg"] = b.Tg;
            if (double.IsFinite(b.TgRi)) o["TgRi"] = b.TgRi;
            if (b.Fingers is { } n) o["Fingers"] = n;
            if (b.UnitWidth is { } w) o["UnitWidth"] = w;
            if (double.IsFinite(b.Id)) o["Id"] = b.Id;
            // Each point: Hz, then NFmin dB, Re Γopt, Im Γopt and Rn Ω measured, then the same modelled.
            var curves = new JsonArray();
            foreach (var (hz, m, f) in b.Curves)
                curves.Add(new JsonArray(hz, m.NFminDb, m.GammaOpt.Real, m.GammaOpt.Imaginary, m.Rn,
                                         f.NFminDb, f.GammaOpt.Real, f.GammaOpt.Imaginary, f.Rn));
            if (curves.Count > 0) o["Curves"] = curves;
            a.Add(o);
        }
        return new JsonObject { ["Biases"] = a };
    }

    public static NoiseFitRecord Parse(JsonNode node, string field)
    {
        var o = CmcExtrinsic.Obj(node, field);
        CmcExtrinsic.Only(o, field, ["Biases"]);
        var list = new List<NoiseBiasFit>();
        if (o["Biases"] is JsonArray a)
            foreach (var n in a)
            {
                var b = CmcExtrinsic.Obj(n!, $"{field}.Biases");
                double D(string k) => b[k]?.GetValue<double>() ?? throw new CmcFormatException($"{field}.Biases.{k}", "it is missing.");
                // Written as an int: a JsonValue holding an int will not convert to a double, and the record is read back
                // from memory (CmcFile.Write validates it) as well as from text.
                int Points() => b["Points"]?.GetValue<int>() ?? throw new CmcFormatException($"{field}.Biases.Points", "it is missing.");
                var curves = new List<(double, TwoPortNoise, TwoPortNoise)>();
                if (b["Curves"] is JsonArray ca)
                    foreach (var pt in ca)
                    {
                        double[] v = [.. ((JsonArray)pt!).Select(x => x!.GetValue<double>())];
                        if (v.Length != 9) throw new CmcFormatException($"{field}.Biases.Curves", "a point is nine numbers.");
                        TwoPortNoise P(int i) => new(Math.Pow(10, v[i] / 10), new Complex(v[i + 1], v[i + 2]), v[i + 3], NoiseFit.ReferenceOhm);
                        curves.Add((v[0], P(1), P(5)));
                    }
                list.Add(new NoiseBiasFit(D("Vgs"), D("Vds"), b["Tg"]?.GetValue<double>() ?? double.NaN, D("Td"),
                                          Points(), D("NFminError"), D("GammaOptError"), D("RnError"))
                {
                    Curves = curves,
                    TgRi = b["TgRi"]?.GetValue<double>() ?? double.NaN,
                    Fingers = b["Fingers"]?.GetValue<int>(),
                    UnitWidth = b["UnitWidth"]?.GetValue<double>(),
                    Id = b["Id"]?.GetValue<double>() ?? double.NaN,
                });
            }
        return new NoiseFitRecord(list);
    }
}

public static class NoiseFit
{
    /// <summary>The reference the step states Γopt on, Ω.</summary>
    public const double ReferenceOhm = 50.0;

    public const string StepName = "Noise";

    /// <summary>How far from a source's stated gate voltage the one drawing its drain current is searched, V: wider than
    /// an S comparison's, since a noise file's stated bias may be another model's gate voltage at that current.</summary>
    public const double NoiseMatchShift = 0.5;


    // ── The document ──────────────────────────────────────────────────────────

    public static NoiseFitSettings Settings(CmcDocument doc) =>
        Step(doc)?["Settings"] is { } s ? NoiseFitSettings.Parse(s, $"Steps.{StepName}.Settings") : NoiseFitSettings.Default;

    public static NoiseFitRecord? Record(CmcDocument doc) =>
        Step(doc)?["Result"] is { } r ? NoiseFitRecord.Parse(r, $"Steps.{StepName}.Result") : null;

    public static void Validate(CmcDocument doc)
    {
        if (Step(doc) is not { } o) return;
        CmcExtrinsic.Only(o, $"Steps.{StepName}", ["Settings", "Result"]);
        Settings(doc);
        Record(doc);
    }

    public static CmcDocument WithSettings(CmcDocument doc, NoiseFitSettings settings)
    {
        var steps = StepsCopy(doc);
        var o = steps[StepName] as JsonObject ?? new JsonObject();
        steps[StepName] = o;
        o["Settings"] = settings.ToJson();
        return doc with { Steps = steps };
    }

    public static CmcDocument Apply(CmcDocument doc, NoiseFitSettings settings, NoiseFitRecord record)
    {
        var steps = StepsCopy(doc);
        steps[StepName] = new JsonObject { ["Settings"] = settings.ToJson(), ["Result"] = record.ToJson() };
        return doc with { Steps = steps };
    }

    private static JsonObject? Step(CmcDocument doc) =>
        doc.Steps is JsonObject s && s[StepName] is { } n ? CmcExtrinsic.Obj(n, $"Steps.{StepName}") : null;

    private static JsonObject StepsCopy(CmcDocument doc) =>
        doc.Steps is JsonObject s ? (JsonObject)JsonNode.Parse(s.ToJsonString())! : new JsonObject();

    /// <summary>
    /// What the export writes as <c>Core.Noise</c>: null with no record. <c>Td</c> is a constant from one bias, and from
    /// several the plane <c>a + b·vgs + c·vds</c> through them by least squares, each input held at the edge of the measured
    /// range; <c>Tg</c> the same, when every bias fitted it.
    /// </summary>
    /// <remarks>Noise is optional: a document with no noise data, or whose data has been removed since the fit, exports a
    /// model with no <c>Core.Noise</c> at all — a complete model, whose core is named as noiseless.</remarks>
    public static ComposedNoise? CoreNoise(CmcDocument doc) =>
        Settings(doc).Sources.Count > 0 && Record(doc) is { Biases.Count: > 0 } r ? CoreNoiseOf(r) : null;

    public static ComposedNoise CoreNoiseOf(NoiseFitRecord r)
        => new(r.FittedTg ? Value(r.Biases, b => b.Tg) : null, Value(r.Biases, b => b.Td))
        {
            // A bias whose data did not support the gate term is zero there, as its own fit had it; the plane is floored at
            // zero, since a density cannot be negative between biases either.
            TgRi = r.Biases.Any(b => double.IsFinite(b.TgRi))
                ? Value(r.Biases, b => double.IsFinite(b.TgRi) ? b.TgRi : 0.0, floorAtZero: true) : null,
        };

    private static NoiseValue Value(IReadOnlyList<NoiseBiasFit> biases, Func<NoiseBiasFit, double> t, bool floorAtZero = false)
    {
        if (biases.Select(b => (b.Vgs, b.Vds)).Distinct().Count() == 1) return NoiseValue.Of(biases.Average(t));
        // A plane in (vgs, vds), least squares, about the biases' mean. A direction with no spread (every bias at one vds,
        // say) takes no term: left in uncentred, a constant column is collinear with the intercept, and the minimum-norm
        // solution splits the intercept between them, so the term carries an arbitrary slope into every extrapolation.
        double mg = biases.Average(b => b.Vgs), md = biases.Average(b => b.Vds);
        bool byVgs = biases.Any(b => Math.Abs(b.Vgs - mg) > 1e-9), byVds = biases.Any(b => Math.Abs(b.Vds - md) > 1e-9);
        var rows = biases.Select(b => new[] { 1.0, byVgs ? b.Vgs - mg : 0.0, byVds ? b.Vds - md : 0.0 }).ToList();
        var y = biases.Select(t).ToArray();
        var c = LeastSquares(rows, y);
        string Lit(double x) => x.ToString("R", CultureInfo.InvariantCulture);
        // Each input is held at the measured range's edge: outside it Td is the nearest measured bias's, not the line's
        // continuation, which runs negative below the lowest bias and without bound above the highest.
        string Held(string v, Func<NoiseBiasFit, double> of, double mean) =>
            $"(min(max({v},{Lit(biases.Min(of))}),{Lit(biases.Max(of))})-({Lit(mean)}))";
        string expr = Lit(c[0]);
        if (byVgs) expr += $"+({Lit(c[1])})*{Held("vgs", b => b.Vgs, mg)}";
        if (byVds) expr += $"+({Lit(c[2])})*{Held("vds", b => b.Vds, md)}";
        if (floorAtZero) expr = $"max({expr},0)";
        return NoiseValue.Of(Constituent.Equation(expr, [ComposedCoreProgram.Vgs, ComposedCoreProgram.Vds]));
    }

    /// <summary>Minimum-norm least squares through the SVD: a direction the rows do not span takes no coefficient.</summary>
    private static double[] LeastSquares(IReadOnlyList<double[]> rows, double[] y)
    {
        int m = rows.Count, n = rows[0].Length;
        var a = new Mat<double>(m, n);
        for (int i = 0; i < m; i++) for (int j = 0; j < n; j++) a[i, j] = rows[i][j];
        var svd = a.Svd();
        var x = new double[n];
        double cut = 1e-10 * svd.S[0];
        for (int k = 0; k < Math.Min(m, n); k++)
        {
            if (!(svd.S[k] > cut)) continue;
            double uty = 0;
            for (int i = 0; i < m; i++) uty += svd.U[i, k] * y[i];
            for (int j = 0; j < n; j++) x[j] += svd.VT[k, j] * uty / svd.S[k];
        }
        return x;
    }

    // ── The data ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Measured noise parameters by bias. A Touchstone two-port with a noise block takes its bias from
    /// <paramref name="source"/>; anything else is a table, one row per line —
    /// <c>Vgs Vds Freq_Hz NFmin_dB |Γopt| ∠Γopt_deg Rn_Ω</c>, Γopt on 50 Ω, <c>#</c> or <c>!</c> starting a comment.
    /// </summary>
    public static IReadOnlyList<(double Vgs, double Vds, IReadOnlyList<(double Hz, TwoPortNoise P)> Rows)> Read(NoiseSource source, string baseDir)
    {
        string path = System.IO.Path.IsPathRooted(source.Path) ? source.Path : System.IO.Path.Combine(baseDir, source.Path);
        if (!File.Exists(path)) throw new ModelingException(source.Path, "the noise data file does not exist.");
        if (System.IO.Path.GetExtension(path).Equals(".s2p", StringComparison.OrdinalIgnoreCase))
        {
            if (source.Vgs is not { } vgs || source.Vds is not { } vds)
                throw new ModelingException(source.Path, "a Touchstone file does not say its bias; state Vgs and Vds for it.");
            var snp = TouchstoneIO.ReadFile(path);
            double r = snp.Z0.Real;
            var rows = snp.NoiseParameters.OrderBy(p => p.FrequencyHz)
                .Select(p => (p.FrequencyHz, new TwoPortNoise(Math.Pow(10, p.NFminDb / 10), p.GammaOpt, p.RnNormalized * r, r))).ToList();
            if (rows.Count == 0) throw new ModelingException(source.Path, "the file has no noise block.");
            return [(vgs, vds, rows)];
        }

        var byBias = new Dictionary<(double, double), List<(double, TwoPortNoise)>>();
        int line = 0;
        foreach (string raw in File.ReadLines(path))
        {
            line++;
            string text = raw.Split('#', '!')[0].Trim();
            if (text.Length == 0) continue;
            var f = text.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);
            if (f.Length != 7 || !f.All(x => double.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
                throw new ModelingException($"{source.Path}:{line}", "a row is Vgs Vds Freq_Hz NFmin_dB |Γopt| ∠Γopt_deg Rn_Ω.");
            double[] v = [.. f.Select(x => double.Parse(x, CultureInfo.InvariantCulture))];
            var key = (v[0], v[1]);
            if (!byBias.TryGetValue(key, out var list)) byBias[key] = list = [];
            list.Add((v[2], new TwoPortNoise(Math.Pow(10, v[3] / 10), Complex.FromPolarCoordinates(v[4], v[5] * Math.PI / 180), v[6], ReferenceOhm)));
        }
        return [.. byBias.Select(kv => (kv.Key.Item1, kv.Key.Item2, (IReadOnlyList<(double, TwoPortNoise)>)[.. kv.Value.OrderBy(x => x.Item1)]))];
    }

    // ── The fit ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Fits <c>Td</c> at one bias, with the gate terms the data supports: <c>TgRi</c>, the gate noise of an intrinsic
    /// resistance in series with Cgs, and <c>Tg</c> when the network has an <c>Ri</c>. The noise correlation of the whole
    /// device is linear in each, <c>C = C₀ + Tg·C_g + TgRi·C_r + Td·C_d</c>, with <c>C₀</c> the rest of the model — the
    /// network's parasitics at the device's temperature, which is the de-embedding. A simulation per term gives its
    /// <c>C_x</c> at the measured frequencies; the terms are then the least-squares fit of the measured chain correlation,
    /// each entry normalised by 4kT0 and 50 Ω. The fullest set whose every term comes out positive and separated is kept,
    /// <c>TgRi</c> before <c>Tg</c>; a term left out is not reported (an <c>Ri</c> then stays at the device temperature).
    /// </summary>
    public static NoiseBiasFit FitBias(ComposedModel model, double vgs, double vds,
                                       IReadOnlyList<(double Hz, TwoPortNoise P)> measured, double ambientC, string scratchDir,
                                       int? fingers = null, double? unitWidth = null)
    {
        if (measured.Count == 0) throw new ModelingException(StepName, "a bias has no noise data.");
        double[] hz = [.. measured.Select(m => m.Hz)];
        bool canTg = ComposedNetworkTemplate.Build(model.Network).HasElement(ComposedNoise.GateResistorName);
        const double T1 = 1.0, Step = 1000.0;

        Mat<Complex>[] Run(double? tg, double td, double? tgri, string tag) =>
            Simulate(model with { Core = model.Core with { Noise = new ComposedNoise(tg is { } g ? NoiseValue.Of(g) : null, NoiseValue.Of(td))
                                                               { TgRi = tgri is { } r ? NoiseValue.Of(r) : null } } },
                     vgs, vds, hz, ambientC, scratchDir, tag, fingers, unitWidth);
        Mat<Complex>[] Less(Mat<Complex>[] x, params (double K, Mat<Complex>[] C)[] terms) =>
            [.. x.Select((m, i) => terms.Aggregate(m, (acc, t) => acc - new Complex(t.K, 0) * t.C[i]))];

        var cm = measured.Select(m => NoiseMetrics.ChainCorrelation(m.P)).ToArray();
        // Without Tg: Ri, if there is one, at the device temperature — the model with no Tg at all.
        var h  = Run(null, T1, T1, "h");
        var cd = Diff(Run(null, T1 + Step, T1, "d"), h, Step);
        var cr = Diff(Run(null, T1, T1 + Step, "r"), h, Step);
        var c0 = Less(h, (T1, cd), (T1, cr));

        double tg = double.NaN, tgri = double.NaN, td;
        if (canTg)
        {
            var a   = Run(T1, T1, T1, "a");
            var cg  = Diff(Run(T1 + Step, T1, T1, "g"), a, Step);
            var c0g = Less(a, (T1, cg), (T1, cd), (T1, cr));
            var (x, ok) = Solve(cm, c0g, [cg, cr, cd]);
            if (ok && x.All(v => v > 0)) { (tg, tgri, td) = (x[0], x[1], x[2]); return Report(); }
            var (y, okr) = Solve(cm, c0, [cr, cd]);
            if (okr && y.All(v => v > 0)) { (tgri, td) = (y[0], y[1]); return Report(); }
            var (z, okg) = Solve(cm, Less(a, (T1, cg), (T1, cd)), [cg, cd]);
            if (okg && z.All(v => v > 0)) { (tg, td) = (z[0], z[1]); return Report(); }
        }
        else
        {
            var (y, okr) = Solve(cm, c0, [cr, cd]);
            if (okr && y.All(v => v > 0)) { (tgri, td) = (y[0], y[1]); return Report(); }
        }
        var (w, _) = Solve(cm, c0, [cd]);
        td = w[0];
        return Report();

        NoiseBiasFit Report()
        {
            // The modelled correlation at the fit, from the same runs: back to noise parameters on 50 Ω.
            var fitted = Run(double.IsFinite(tg) ? tg : null, td, double.IsFinite(tgri) ? tgri : null, "fit");
            double nf = 0, gm = 0, rn = 0;
            var curves = new List<(double, TwoPortNoise, TwoPortNoise)>();
            for (int i = 0; i < hz.Length; i++)
            {
                var meas = NoiseMetrics.FromChainCorrelation(cm[i], ReferenceOhm);
                var mod  = NoiseMetrics.FromChainCorrelation(fitted[i], ReferenceOhm);
                curves.Add((hz[i], meas, mod));
                nf += Math.Pow(mod.NFminDb - meas.NFminDb, 2);
                gm += Math.Pow((mod.GammaOpt - meas.GammaOpt).Magnitude, 2);
                rn += Math.Pow((mod.Rn - meas.Rn) / meas.Rn, 2);
            }
            int n = hz.Length;
            return new NoiseBiasFit(vgs, vds, tg, td, n, Math.Sqrt(nf / n), Math.Sqrt(gm / n), Math.Sqrt(rn / n))
                { Curves = curves, Fingers = fingers, UnitWidth = unitWidth, TgRi = tgri };
        }
    }

    private static Mat<Complex>[] Diff(Mat<Complex>[] hi, Mat<Complex>[] lo, double step) =>
        [.. hi.Select((x, i) => new Complex(1 / step, 0) * (x - lo[i]))];

    /// <summary>The four real numbers of a chain correlation, each scaled to order one by 4kT0 and 50 Ω.</summary>
    private static double[] Vec(Mat<Complex> c)
    {
        double s = 4 * NoiseMetrics.KT0;
        return [c[0, 0].Real / (s * ReferenceOhm), c[1, 1].Real * ReferenceOhm / s, c[0, 1].Real / s, c[0, 1].Imaginary / s];
    }

    /// <summary>Least squares of <c>measured − c0 ≈ Σ x_k·basis_k</c> over every frequency; false when the basis does not
    /// separate the unknowns.</summary>
    private static (double[] X, bool Ok) Solve(Mat<Complex>[] measured, Mat<Complex>[] c0, Mat<Complex>[][] basis)
    {
        int k = basis.Length;
        var rows = new List<double[]>();
        var y = new List<double>();
        for (int i = 0; i < measured.Length; i++)
        {
            var r = Vec(measured[i]); var z = Vec(c0[i]);
            var b = basis.Select(bk => Vec(bk[i])).ToArray();
            for (int e = 0; e < 4; e++)
            {
                rows.Add([.. b.Select(bk => bk[e])]);
                y.Add(r[e] - z[e]);
            }
        }
        var a = new Mat<double>(rows.Count, k);
        for (int i = 0; i < rows.Count; i++) for (int j = 0; j < k; j++) a[i, j] = rows[i][j];
        var svd = a.Svd();
        bool ok = svd.S[k - 1] > 1e-8 * svd.S[0];
        return (LeastSquares(rows, [.. y]), ok);
    }

    /// <summary>
    /// The chain correlation of <paramref name="model"/> at one bias and the measured frequencies: the S-parameter noise
    /// analysis of the device between 50 Ω ports, biased through ideal tees (1 H feeds, 1 F blocks — lossless, so noiseless).
    /// </summary>
    private static Mat<Complex>[] Simulate(ComposedModel model, double vgs, double vds, double[] hz, double ambientC,
                                           string scratchDir, string tag, int? fingers, double? unitWidth)
    {
        Directory.CreateDirectory(scratchDir);
        string file = System.IO.Path.Combine(scratchDir, $"noise-{tag}-{Guid.NewGuid():N}.cmodel");
        CmodelFile.Write(model, file);
        string N(double x) => x.ToString("R", CultureInfo.InvariantCulture);
        string size = fingers is { } nf && unitWidth is { } uw ? $"  N={nf}  W={N(uw)}" : "";
        string cnl = $"""
            temp = {N(ambientC)}
            Port:P1  p1 0  Num=1 Z=50 Ohm
            Port:P2  p2 0  Num=2 Z=50 Ohm
            C:CB1  p1 g  C=1 F
            C:CB2  p2 d  C=1 F
            L:LG  vg g  L=1 H
            L:LD  vd d  L=1 H
            Vdc:VG  vg 0  Vdc={N(vgs)}
            Vdc:VD  vd 0  Vdc={N(vds)}
            ComposedFET:X1  g d 0  File="{file}"{size}
            """;
        try
        {
            var (lib, tb) = new CnlReader().Read(cnl);
            using var nl = new Elaborator(lib).Elaborate(tb);
            var ds = SParameterEngine.Run(nl, hz, AnalysisSettings.Default.WithNoise(true));
            var s  = ds["S"];
            var cs = ds["Cs"];
            var z0 = new[] { new Complex(50, 0), new Complex(50, 0) };
            var result = new Mat<Complex>[hz.Length];
            for (int i = 0; i < hz.Length; i++)
            {
                var sm = new Mat<Complex>(2, 2);
                var cm = new Mat<Complex>(2, 2);
                for (int p = 0; p < 2; p++)
                    for (int q = 0; q < 2; q++) { sm[p, q] = (Complex)s[i, p, q]; cm[p, q] = (Complex)cs[i, p, q]; }
                result[i] = NoiseMetrics.ChainCorrelation(NoiseMetrics.FromWaves(sm, cm, z0, ReferenceOhm));
            }
            return result;
        }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }

    /// <summary>Reads the <c>.cmc</c>, fits every source's biases with the model its records assemble, and writes the record
    /// — what the window and the <c>model</c> verb both call.</summary>
    public static NoiseFitRecord FitFile(string cmcPath, RunControl? rc = null)
    {
        cmcPath = System.IO.Path.GetFullPath(cmcPath);
        var doc = CmcFile.Read(cmcPath);
        var settings = Settings(doc);
        if (settings.Sources.Count == 0)
            throw new ModelingException(StepName, "it has no measured noise data; add a noise-parameter file.");
        string dir = System.IO.Path.GetDirectoryName(cmcPath)!;
        string scratch = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"crf-noise-fit-{Guid.NewGuid():N}");
        try
        {
            var model = CmodelExport.Assemble(cmcPath, doc with { Steps = WithoutNoise(doc.Steps) }, scratch);
            string modelFile = System.IO.Path.Combine(scratch, "bias.cmodel");
            Directory.CreateDirectory(scratch);
            CmodelFile.Write(model, modelFile);
            var fits = new List<NoiseBiasFit>();
            foreach (var source in settings.Sources)
                foreach (var (stated, vds, rows) in Read(source, dir))
                {
                    rc?.ThrowIfCancellationRequested();
                    double vgs = stated;
                    if (source.Id is { } id)
                    {
                        string device = ValidationBench.Device(modelFile, source.Fingers ?? model.BasePeriphery.Fingers, false, "g", "d",
                                                               w: source.UnitWidth);
                        vgs = ModelValidation.GateVoltageFor(device, settings.AmbientC, vds, id, stated, NoiseMatchShift)
                              ?? throw new ModelingException(source.Path,
                                     $"no gate voltage within {NoiseMatchShift:G3} V of {stated:G4} V draws its {1e3 * id:G4} mA at Vds {vds:G4} V in the model.");
                    }
                    var fit = FitBias(model, vgs, vds, rows, settings.AmbientC, scratch, source.Fingers, source.UnitWidth);
                    fits.Add(source.Id is { } i ? fit with { Id = i } : fit);
                }
            var record = new NoiseFitRecord(fits);
            CmcFile.Write(cmcPath, Apply(CmcFile.Read(cmcPath), settings, record));
            return record;
        }
        finally { try { Directory.Delete(scratch, recursive: true); } catch (IOException) { } }
    }

    private static JsonNode? WithoutNoise(JsonNode? steps)
    {
        if (steps is not JsonObject s) return steps;
        var copy = (JsonObject)JsonNode.Parse(s.ToJsonString())!;
        copy.Remove(StepName);
        return copy;
    }
}
