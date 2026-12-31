// The Load-pull step (brief-pa-designer.md, R-pa-13): each device of the design pulled at its drain pads, at its package's lead, or the whole amplifier at its
// connector. circuitRF's pursuit finds the loads of most power and most efficiency; its loadpull runs the grid round them. What the design presents is read
// in the whole amplifier, at every plane, over the drive and the band.
using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class LoadPullStep
{
    private const double LeastR = 0.1;

    private static string F(double v, string fmt = "0.0") => v.ToString(fmt, CultureInfo.InvariantCulture);
    private static string N(double v) => v.ToString("G6", CultureInfo.InvariantCulture);
    internal static string Z(Complex z) => double.IsFinite(z.Real) ? $"{F(z.Real, z.Magnitude < 20 ? "0.0" : "0")}{(z.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(z.Imaginary), z.Magnitude < 20 ? "0.0" : "0")}" : "—";
    private static double Dbm(double watts) => 10 * Math.Log10(1000 * watts);
    private static string Written(Complex z) => $"{N(z.Real)}{(z.Imaginary < 0 ? "-" : "+")}j*{N(Math.Abs(z.Imaginary))}";

    /// <summary>What two loads are apart, as the VSWR between them.</summary>
    internal static double Vswr(Complex a, Complex b)
    {
        double s = ((b - a) / (b + Complex.Conjugate(a))).Magnitude;
        return s < 1 ? (1 + s) / (1 - s) : double.PositiveInfinity;
    }

    /// <summary>An impedance as typed: 5, 5+j*2, 5-j2.</summary>
    internal static Complex? Typed(string text)
    {
        var m = Regex.Match(text.Replace(" ", "").Replace("Ω", "").Replace('−', '-'), @"^([+-]?[\d.]+(?:e[+-]?\d+)?)?(?:([+-]?)j\*?([\d.]+(?:e[+-]?\d+)?)|([+-][\d.]+)j)?$", RegexOptions.IgnoreCase);
        if (!m.Success || m.Length == 0) return null;
        double D(Group g) => g.Success && double.TryParse(g.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
        return new(D(m.Groups[1]), m.Groups[3].Success ? (m.Groups[2].Value == "-" ? -1 : 1) * D(m.Groups[3]) : D(m.Groups[4]));
    }

    private static (double From, double Step, double To)? Range(string text)
    {
        double[] v = [.. text.Split(':').Select(t => double.TryParse(t.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d : double.NaN)];
        return v.Length == 3 && v.All(double.IsFinite) && v[1] > 0 && v[2] >= v[0] ? (v[0], v[1], v[2]) : null;
    }

    /// <summary>The settings a run answers to; how a plane is drawn is not one of them.</summary>
    private static string Asked(Inputs inp)
    {
        var p = inp.Pull;
        return string.Join('|', [string.Join(',', p.Tags), .. p.Rows.Where(r => r.On).Select(r => $"{r.Plane}{r.SmithGrid}{(r.SmithGrid ? r.Z0 : "")}{r.R}{r.X}"), p.Bias, p.Bias == "Typed" ? N(p.Vgs) : "", p.Frequencies, p.Frequencies == "List" ? p.List : "",
            N(p.CompressionDb), p.Harmonics, p.Harmonics == "Typed" ? p.H2 + p.H3 : "", p.Matched ? N(p.BackoffDb) : "", p.On3d ? "3D" : ""]);
    }

    private static double[] Frequencies(Inputs inp, Phase4 p4)
    {
        double lo = p4.Spec.Low, hi = p4.Spec.High;
        if (inp.Pull.Frequencies == "List")
        {
            double[] typed = [.. Regex.Split(inp.Pull.List.Trim(), @"[,;]\s*").Select(t => Regex.Match(t.Trim(), @"^([\d.]+)\s*(GHz|MHz)?$", RegexOptions.IgnoreCase)).Where(m => m.Success)
                .Select(m => double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) is var v && m.Groups[2].Value.Equals("MHz", StringComparison.OrdinalIgnoreCase) ? v * 1e6 : m.Groups[2].Length > 0 || v < 100 ? v * 1e9 : v * 1e6).Where(f => f is > 1e8 and < 1e11).Distinct().Order()];
            return typed.Length > 0 ? typed : [(lo + hi) / 2];
        }
        return inp.Pull.Frequencies == "Edges and centre" && hi > lo ? [lo, (lo + hi) / 2, hi] : [(lo + hi) / 2];
    }

    /// <summary>The planes and devices asked for that the bench has; a connector is pulled once, whatever the device.</summary>
    private static (PullRow Row, string Tag)[] Asks(Inputs inp) =>
        [.. inp.Pull.Rows.Where(r => r.On).SelectMany(r => r.Plane == PullPlane.Connector ? [(r, inp.Pull.Tags[0])] : inp.Pull.Tags.Select(t => (r, t)))];

    /// <summary>The bench of the design the planes are cut out of: on its board, in its package, or the bare amplifier.</summary>
    private static (string Cnl, string Design)? Source(Inputs inp, Heavy h, Phase4 p4, JsonNode? id, JsonNode? state, JsonArray? messages)
    {
        var q = InputStep.Compute(inp, p4, state);
        string? cnl = ReviewStep.Bench(inp, h, p4, q, id, state)?.Cnl;
        try
        {
            var spec = CircuitStep.Spec(inp, p4, q);
            cnl ??= Placement.Cells(spec).FirstOrDefault(c => c.Name == CircuitStep.Name(inp) + "_driveup")?.Cnl;
            if (cnl is null) return null;
            if (!inp.Pull.On3d) return (cnl, CircuitStep.DesignOf(cnl));
            var cells = ModuleStep.On(inp) ? ModuleStep.Cells(inp, spec) : spec.Packaged is not null && Networks.PackagedPlan(inp, h, id) is { } plan ? PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, plan, spec)) : [];
            var (on, why) = EmStep.Ready(inp, p4, spec, cells, state);
            if (on is null) { messages?.Add(Designer.Msg("error", why!)); return null; }
            return (on.All(cnl), CircuitStep.DesignOf(cnl) + on.Key);
        }
        catch (ArgumentException e) { messages?.Add(Designer.Msg("error", e.Message)); return null; }
    }

    private static Npy? Simulate(Inputs inp, JsonNode? id, string cnl, string stem, string? analysis, string what, JsonArray messages, string? file = null)
    {
        File.WriteAllText(Path.Combine(Designer.Staging!, stem + ".cnl"), cnl);
        var call = new JsonObject { ["call"] = "simulate", ["cnl"] = stem + ".cnl", ["partial"] = true };
        if (analysis is not null) call["analysis"] = analysis;
        if (inp.PcbTech.Length > 0) call["technology"] = inp.PcbTech;
        if (file is not null) call["loadpullFile"] = file;
        var reply = Designer.Host!(id, Designer.OnBar(call));
        if ((string?)reply["result"] is not { } result) { messages.Add(Designer.Msg("error", $"{what}: {(string?)reply["error"] ?? "no result"}")); return null; }
        return new Npy(Path.IsPathRooted(result) ? result : Path.Combine(Designer.Staging!, result));
    }

    /// <summary>The whole amplifier with a probe at every plane, over the drive.</summary>
    private sealed record InPlace(double[] F, int Drives, double[] Watts, double[] InDbm, Npy Run)
    {
        /// <summary>The drive where the gain at a frequency is down by <paramref name="db"/> from its most, or of most power short of that.</summary>
        public int Peak(int f, double db)
        {
            double most = double.NegativeInfinity;
            int best = 0;
            for (int d = 0; d < Drives; d++)
            {
                double p = Watts[f * Drives + d];
                if (!double.IsFinite(p) || p <= 0) continue;
                double g = Dbm(p) - InDbm[d];
                most = Math.Max(most, g);
                if (p > Watts[f * Drives + best] || !double.IsFinite(Watts[f * Drives + best])) best = d;
                if (g <= most - db) break;
            }
            return best;
        }
        public int Near(int f, double watts) => Enumerable.Range(0, Drives).Where(d => Watts[f * Drives + d] is > 0 and < double.PositiveInfinity).MinBy(d => Math.Abs(Math.Log(Watts[f * Drives + d] / watts)));
        public (Complex[] Load, Complex[] Input) At(string tag, PullPlane plane, int f, int d) =>
            PullBench.Seen(tag, plane, _v ??= Run.Rows("V"), _i ??= Run.Rows("I"), (r, k) => Run.At("V", f * Drives + d, r, k), (r, k) => Run.At("I", f * Drives + d, r, k), 3);
        private string[]? _v, _i;
    }

    private static InPlace? Whole(Inputs inp, JsonNode? id, string bench, double[] fs, JsonArray messages)
    {
        var run = Simulate(inp, id, PullBench.InPlace(bench, fs, 5), "pull_in_place", "SWF", "Load-pull, the loads of the design", messages);
        if (run is null) return null;
        var (w, _) = run.Reals("Pout_W");
        int nd = w.Length / fs.Length;
        double volts = double.Parse(Regex.Match(bench, @"(?m)^V_1Tone:SRC .*\bV=([\d.eE+-]+)\*vn").Groups[1].Value, CultureInfo.InvariantCulture);
        return new(fs, nd, w, [.. Enumerable.Range(1, nd).Select(k => Dbm(Math.Pow(0.05 * k * volts, 2) / 400))], run);
    }

    /// <summary>The Run button: the state's <c>pull</c>, or null where nothing was run.</summary>
    public static JsonObject? Act(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonArray messages)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Run works inside circuitRF.")); return null; }
        var pull = inp.Pull;
        if (!pull.On) { messages.Add(Designer.Msg("warning", "Tick Load-pull first.", "pullOn")); return null; }
        var asks = Asks(inp);
        if (asks.Length == 0) { messages.Add(Designer.Msg("warning", "Tick a plane.", "pullPlanes")); return null; }
        Complex h2 = 50, h3 = 50;
        if (pull.Harmonics == "Typed")
        {
            if (Typed(pull.H2) is not { } a || a.Real < 0) { messages.Add(Designer.Msg("error", "2f0 is an impedance, as 0.5+j*2.", "pullH2")); return null; }
            if (Typed(pull.H3) is not { } b || b.Real < 0) { messages.Add(Designer.Msg("error", "3f0 is an impedance, as 0.5+j*2.", "pullH3")); return null; }
            (h2, h3) = (a, b);
        }
        var p4 = Networks.Compute(inp, h, state);
        if (Source(inp, h, p4, id, state, messages) is not { } of) { if (messages.Count == 0) messages.Add(Designer.Msg("error", "Load-pull needs a designed input.")); return null; }
        string bench = of.Cnl, name = CircuitStep.Name(inp);
        double[] fs = Frequencies(inp, p4), all = [.. fs.Append(p4.Spec.Low).Append(p4.Spec.High).Append((p4.Spec.Low + p4.Spec.High) / 2).Distinct().Order()];
        var clock = System.Diagnostics.Stopwatch.StartNew();
        Designer.Stage("The loads the design presents", 0, 0.06);
        if (Whole(inp, id, bench, all, messages) is not { } whole) return null;
        var runs = new JsonArray();
        try
        {
            foreach (var (n, (row, tag)) in asks.Index())
            {
                double from = 0.06 + 0.94 * n / asks.Length, to = 0.06 + 0.94 * (n + 1) / asks.Length;
                string plane = row.Plane.ToString(), what = row.Plane == PullPlane.Connector ? "Connector" : $"{Label(inp, tag)}, {PullBench.Said(row.Plane)}";
                if (row.Plane != PullPlane.Connector && !PullBench.Has(bench, tag, row.Plane)) { messages.Add(Designer.Msg("warning", $"{what}: not in this design.", "pullPlanes")); continue; }
                if (One(inp, p4, id, name, bench, whole, row, tag, what, fs, h2, h3, from, to, messages) is { } run) runs.Add(run);
            }
        }
        catch (ArgumentException e) { messages.Add(Designer.Msg("error", e.Message)); }
        if (runs.Count == 0) return null;
        return new JsonObject { ["pull"] = new JsonObject { ["design"] = of.Design, ["asked"] = Asked(inp), ["comp"] = pull.CompressionDb, ["on"] = pull.On3d ? EmStep.On3dEm : EmStep.OnEquations, ["seconds"] = Math.Round(clock.Elapsed.TotalSeconds), ["runs"] = runs } };
    }

    private static string Label(Inputs inp, string tag) => tag == "driver" ? "Driver" : inp.Paths.FirstOrDefault(p => p.Path.Tag == tag)?.Path.Label ?? tag;

    /// <summary>One plane of one device: what stands round it, the search, and the grid round what it found.</summary>
    private static JsonObject? One(Inputs inp, Phase4 p4, JsonNode? id, string name, string bench, InPlace whole, PullRow row, string tag, string what, double[] fs, Complex h2, Complex h3, double from, double to, JsonArray messages)
    {
        var pull = inp.Pull;
        bool connector = row.Plane == PullPlane.Connector;
        double at = from;
        double Part(double share) => from + share * (to - from);
        string stem = $"pull_{(connector ? "" : tag + "_")}{PullBench.Said(row.Plane)}";
        int[] index = [.. fs.Select(f => Array.IndexOf(whole.F, f))];
        PullTerms[] terms;
        if (connector) terms = [.. fs.Select(f => new PullTerms(f, [50, 50, 50], [50, pull.Harmonics == "Typed" ? h2 : 50, pull.Harmonics == "Typed" ? h3 : 50]))];
        else
        {
            Designer.Stage($"{what}: what it sees", at, Part(0.05));
            string[] tags = [.. inp.Paths.Select(p => p.Path.Tag).Append("driver").Where(t => PullBench.Has(bench, t, row.Plane))];
            var around = Simulate(inp, id, PullBench.Around(bench, row.Plane, tags, 0.9 * fs[0], 3.1 * fs[^1], 441), stem + "_around", null, what, messages);
            if (around is null) return null;
            var (f, s) = around.SMatrix("S", 2 + 2 * tags.Length);
            double[] refs = [50, 50, .. tags.SelectMany(_ => new double[] { 5, 10 })];
            Complex[] ends = [50, 50, .. tags.SelectMany(_ => new Complex[] { 5, 1000 })];
            int gate = 2 + 2 * Array.IndexOf(tags, tag);
            bool held = false;
            Complex Passive(Complex z) { if (z.Real >= LeastR) return z; held = true; return new(LeastR, z.Imaginary); }
            terms = [.. fs.Select((f0, k) =>
            {
                var load = whole.At(tag, row.Plane, index[k], whole.Peak(index[k], pull.CompressionDb)).Load;
                if (pull.Harmonics != "As the design") (load[1], load[2]) = (h2, h3);
                return new PullTerms(f0, [.. new[] { 1, 2, 3 }.Select(n => Passive(PullBench.SeenAt(s[Enumerable.Range(0, f.Length).MinBy(i => Math.Abs(f[i] - n * f0))], gate, refs, ends)))], [.. load.Select(Passive)]);
            })];
            if (held) messages.Add(Designer.Msg("info", $"{what}: a load whose resistance is below {F(LeastR)} Ω in the design, as the other device drives it, is held at {F(LeastR)} Ω."));
        }
        double peakIn = whole.InDbm[whole.Peak(index[fs.Length / 2], pull.CompressionDb)];
        double low = peakIn - (connector ? 16 : row.Plane == PullPlane.Package ? 18 : 20), high = peakIn + 12;
        double? vgs = connector ? null : pull.Bias switch { "Typed" => pull.Vgs, "Class AB" when tag == "peak" => Gate(bench, "main"), _ => null };
        // as they are kept, so that the placed bench is this run to the last digit
        static Complex As(Complex v) => ReviewStep.Pair((JsonNode)ReviewStep.Pair(v));
        terms = [.. terms.Select(t => t with { Source = [.. t.Source.Select(As)], Load = [.. t.Load.Select(As)] })];
        PullSpec Spec(string? grid) => new(name, tag, row.Plane, terms, pull.CompressionDb, grid, Math.Round(low), Math.Round(high)) { Vgs = vgs };

        (Complex P, Complex E, Complex SourceP, Complex SourceE, bool Found)[]? Search(string which, double until)
        {
            Designer.Stage($"{what}: {which}", at, until);
            at = until;
            var found = Simulate(inp, id, PullBench.Bench(bench, Spec(null)), stem + "_search", "SWP", what, messages);
            if (found is null) return null;
            double[] C(string cube) => found.Reals(cube).Values;
            var (pr, pi, er, ei, sr, si, tr, ti) = (C("MXP_ZRe"), C("MXP_ZIm"), C("MXE_ZRe"), C("MXE_ZIm"), C("MXP_ZsourceRe"), C("MXP_ZsourceIm"), C("MXE_ZsourceRe"), C("MXE_ZsourceIm"));
            var (cp, ce) = (C("MXP_Converged"), C("MXE_Converged"));
            return [.. fs.Select((_, k) => (new Complex(pr[k], pi[k]), new Complex(er[k], ei[k]), new Complex(sr[k], si[k]), new Complex(tr[k], ti[k]), cp[k] > 0 && ce[k] > 0))];
        }
        if (Search("the best loads", Part(pull.Matched ? 0.35 : 0.6)) is not { } best) return null;
        if (pull.Matched)
        {
            terms = [.. terms.Select((t, k) => best[k].SourceP is { Real: > 0 } zs ? t with { Source = [As(zs), .. t.Source[1..]] } : t)];
            if (Search("the best loads, source matched", Part(0.65)) is not { } again) return null;
            best = again;
        }
        for (int k = 0; k < fs.Length; k++) if (!best[k].Found) messages.Add(Designer.Msg("warning", $"{what}, {Designer.Fq(fs[k])}: the search did not settle; its loads are the best it came to."));

        // the grid: over what was found and what the design presents
        Complex[] over = [.. best.SelectMany(b => new[] { b.P, b.E }).Concat(terms.Select(t => t.Load[0])).Where(z => double.IsFinite(z.Real) && z.Real > 0)];
        if (!Grid(row, over, connector, messages, out string grid, out double z0)) return null;
        // the best loads and the design's own are solved too, not read between the grid's
        Complex[] own = [.. fs.SelectMany((_, k) => new[] { best[k].P, best[k].E, terms[k].Load[0] })];
        grid = $"{grid[..^1]},Also={string.Join(";", own.Select(z => Written(z.Real > 0 ? z : new(LeastR, 0))))})";
        Designer.Stage($"{what}: the grid", at, to);
        var spec = Spec(grid);
        if (Simulate(inp, id, PullBench.Bench(bench, spec), stem, "SWF", what, messages, stem + ".spl") is not { } run) return null;
        var z = run.Complexes("ZLoad");
        double[] G(string cube) => run.Reals(cube).Values;
        var (gain, watts, eff, ampm, zr, zi) = (G("Gt_dB"), G("Pout_W"), G("Efficiency"), G("AMPM_deg"), G("Zin_real"), G("Zin_imag"));
        int nd = run.Reals("Gt_dB").Shape[^1], all = gain.Length / nd / fs.Length, loads = all - own.Length;
        var byF = new JsonArray();
        for (int k = 0; k < fs.Length; k++)
        {
            var got = new List<PullBench.Pulled>();
            int short_ = 0;
            PullBench.Pulled? At(int i)
            {
                int o = (k * all + i) * nd;
                double[] C(double[] v) => v[o..(o + nd)];
                return PullBench.At(z[z.Length == all ? i : k * all + i], pull.CompressionDb, C(gain), C(watts), C(eff), C(ampm), [.. C(zr).Zip(C(zi), (x, y) => new Complex(x, y))]);
            }
            for (int i = 0; i < loads; i++) if (At(i) is { Compressed: true } q) got.Add(q); else short_++;
                        byF.Add(new JsonObject
            {
                ["f"] = fs[k], ["mxp"] = ReviewStep.Pair(best[k].P), ["mxe"] = ReviewStep.Pair(best[k].E), ["short"] = short_,
                ["source"] = new JsonArray([.. terms[k].Source.Select(v => (JsonNode)ReviewStep.Pair(v))]), ["load"] = new JsonArray([.. terms[k].Load.Select(v => (JsonNode)ReviewStep.Pair(v))]),
                ["own"] = new JsonArray([.. new[] { 0, 1, 2 }.Select(n => At(loads + 3 * k + n) is { } q ? (JsonNode?)Kept(q) : null)]),
                ["pulled"] = new JsonArray([.. got.Select(q => (JsonNode)Kept(q))]),
            });
        }
        var made = new JsonObject
        {
            ["tag"] = connector ? "" : tag, ["what"] = what, ["plane"] = row.Plane.ToString(), ["smith"] = row.SmithGrid, ["z0"] = z0, ["grid"] = grid, ["low"] = spec.FromDbm, ["high"] = spec.ToDbm, ["vgs"] = vgs, ["bias"] = connector ? null : vgs ?? Gate(bench, tag), ["mm"] = connector ? null : Width(inp, p4, tag), ["f"] = byF, ["cell"] = PullBench.CellName(name, tag, row.Plane),
        };
        if (!connector)
        {
            // the design's own loads: over the band at its peak and at its average power, and over the drive at the middle
            double back = Math.Pow(10, -inp.OboDb / 10);
            JsonArray Band(Func<int, int> d) => new([.. Enumerable.Range(0, whole.F.Length).Select(f => (JsonNode)ReviewStep.Pair(whole.At(tag, row.Plane, f, d(f)).Load[0]))]);
            int mid = index[fs.Length / 2];
            made["band"] = ReviewStep.Numbers(whole.F);
            made["peak"] = Band(f => whole.Peak(f, pull.CompressionDb));
            made["backoff"] = Band(f => whole.Near(f, back * whole.Watts[f * whole.Drives + whole.Peak(f, pull.CompressionDb)]));
            if (!inp.OnePath && tag != "driver")
                made["path"] = new JsonArray([.. Enumerable.Range(0, whole.Peak(mid, pull.CompressionDb) + 1).Where(d => double.IsFinite(whole.Watts[mid * whole.Drives + d])).Select(d => (JsonNode)ReviewStep.Pair(whole.At(tag, row.Plane, mid, d).Load[0]))]);
        }
        string kept = Path.Combine(Designer.Staging!, stem + ".spl");
        if (File.Exists(kept)) made["file"] = Packed(File.ReadAllText(kept));
        return made;
    }

    private static JsonArray Kept(PullBench.Pulled q) => ReviewStep.Numbers([q.Z.Real, q.Z.Imaginary, q.Watts, q.Efficiency, q.Gain, q.AmPm, q.Input.Real, q.Input.Imaginary, q.Compressed ? 1 : 0]);
    private static PullBench.Pulled? Kept(JsonNode? n) => ReviewStep.Doubles(n) is { Length: > 7 } v ? new(new(v[0], v[1]), v[2], v[3], v[4], v[5], new(v[6], v[7]), v.Length < 9 || v[8] > 0) : null;

    private static double? Gate(string bench, string tag) => Regex.Match(bench, $@"(?m)^Vg_{tag}\s*=\s*(-?[\d.]+)") is { Success: true } m ? double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : null;

    /// <summary>The gate width of a device of the design, mm; 0 where it is not known, as a driver's is not.</summary>
    private static double Width(Inputs inp, Phase4 p4, string tag) => inp.Paths.Index().Where(p => p.Item.Path.Tag == tag).Select(p => p4.Design.Paths[p.Index].Mm).FirstOrDefault();

    private static string Packed(string text)
    {
        using var o = new MemoryStream();
        using (var z = new GZipStream(o, CompressionLevel.SmallestSize)) z.Write(Encoding.UTF8.GetBytes(text));
        return Convert.ToBase64String(o.ToArray());
    }

    private static string Unpacked(string text)
    {
        using var z = new StreamReader(new GZipStream(new MemoryStream(Convert.FromBase64String(text)), CompressionMode.Decompress));
        return z.ReadToEnd();
    }

    /// <summary>A plane's grid as the directive takes it: as typed, or round the loads it has to cover.</summary>
    private static bool Grid(PullRow row, Complex[] over, bool connector, JsonArray messages, out string grid, out double z0)
    {
        grid = "";
        z0 = double.TryParse(row.Z0, NumberStyles.Float, CultureInfo.InvariantCulture, out double typed) && typed > 0 ? typed : connector ? 50 : Math.Max(1, Math.Round(Math.Exp(over.Average(z => Math.Log(z.Magnitude)))));
        double z = z0;
        bool No(string column, string text) { messages.Add(Designer.Msg("error", text, "pullPlanes", (int)row.Plane, column)); return false; }
        if (row.SmithGrid)
        {
            Complex G(Complex q) => (q - z) / (q + z);
            Complex[] g = [.. over.Select(G)];
            Complex centre = new((g.Min(q => q.Real) + g.Max(q => q.Real)) / 2, (g.Min(q => q.Imaginary) + g.Max(q => q.Imaginary)) / 2);
            if (row.X is not ("auto" or "")) { if (Typed(row.X) is not { Real: >= 0 } c) return No("x", "A Smith grid's centre is an impedance, as 5+j*2."); centre = G(c); }
            double radius = Math.Min(g.Max(q => (q - centre).Magnitude) + 0.2, 0.95);
            if (row.R is not ("auto" or "")) { if (!double.TryParse(row.R, NumberStyles.Float, CultureInfo.InvariantCulture, out radius) || radius is <= 0 or >= 1) return No("r", "A Smith grid's radius is between 0 and 1."); }
            var c0 = z * (1 + centre) / (1 - centre);
            grid = $"smith(Z0={N(z)},C={Written(c0)},R={N(Math.Round(radius, 3))},N=13)";
            return true;
        }
        double typical = over.Average(q => q.Magnitude), r0 = over.Min(q => q.Real), r1 = over.Max(q => q.Real), x0 = over.Min(q => q.Imaginary), x1 = over.Max(q => q.Imaginary);
        double more = Math.Max(0.35 * typical, 0.35 * Math.Max(r1 - r0, x1 - x0));
        var (ra, rs, rb) = PullBench.Even(Math.Max(0.4 * r0, 0), r1 + more, 9);
        if (ra <= 0) ra = rs;
        var (xa, xs, xb) = PullBench.Even(x0 - more, x1 + more, 9);
        if (row.R is not ("auto" or "")) { if (Range(row.R) is not { } t) return No("r", "R is start:step:stop, as 2:1:12."); (ra, rs, rb) = t; }
        if (row.X is not ("auto" or "")) { if (Range(row.X) is not { } t) return No("x", "X is start:step:stop, as -5:1:10."); (xa, xs, xb) = t; }
        if (((rb - ra) / rs + 1) * ((xb - xa) / xs + 1) > 900) return No("r", "More than 900 loads. Take larger steps.");
        grid = $"rect(R={N(ra)}:{N(rs)}:{N(rb)},X={N(xa)}:{N(xs)}:{N(xb)})";
        return true;
    }

    /// <summary>The placed benches of the last run, each with its load-pull file, where it was of the design as it is.</summary>
    public static IEnumerable<PlacedCell> Placed(Inputs inp, Heavy h, Phase4 p4, JsonNode? id, JsonNode? state)
    {
        if (!inp.Pull.On || state?["pull"] is not JsonObject made) yield break;
        var on3 = (string?)made["on"] == EmStep.On3dEm;
        inp.Pull = inp.Pull with { On3d = on3 };
        if (Source(inp, h, p4, id, state, null) is not { } of || of.Design != (string?)made["design"]) yield break;
        foreach (var run in made["runs"]!.AsArray().OfType<JsonObject>())
        {
            var plane = Enum.Parse<PullPlane>((string)run["plane"]!);
            Complex[] Of(JsonNode? n) => [.. n!.AsArray().Select(ReviewStep.Pair)];
            PullTerms[] terms = [.. run["f"]!.AsArray().Select(f => new PullTerms((double)f!["f"]!, Of(f["source"]), Of(f["load"])))];
            string cell = (string)run["cell"]!, tag = (string)run["tag"]!;
            var spec = new PullSpec(CircuitStep.Name(inp), tag, plane, terms, (double)made["comp"]!, (string)run["grid"]!, (double)run["low"]!, (double)run["high"]!) { Vgs = (double?)run["vgs"] };
            if (PullBench.Product(of.Cnl, spec.Name, tag, plane) is { } own) yield return new PlacedCell(own.Name, "variant", own.Cnl, new Dictionary<string, string>());
            yield return new PlacedCell(cell, "bench", PullBench.Bench(of.Cnl, spec), new Dictionary<string, string>())
            {
                Files = (string?)run["file"] is { } packed ? new Dictionary<string, string> { [cell + ".spl"] = Unpacked(packed) } : new Dictionary<string, string>(),
            };
        }
    }

    // ── what the page shows ────────────────────────────────────────────────────

    /// <summary>One plane's results at one frequency.</summary>
    /// <param name="Power">The load of most power, <paramref name="Efficient"/> of most efficiency and <paramref name="Own"/> the design's, each solved as itself.</param>
    internal sealed record Drawn(JsonObject Run, PullPlane Plane, double F, PullBench.Lattice Lattice, IReadOnlyList<PullBench.Pulled> Loads, PullBench.Pulled Power, PullBench.Pulled Efficient, PullBench.Pulled? Own, Complex Design)
    {
        public string What => (string)Run["what"]!;
    }

    internal static List<Drawn> Results(JsonNode? state)
    {
        var list = new List<Drawn>();
        foreach (var run in (state?["pull"]?["runs"] as JsonArray ?? []).OfType<JsonObject>())
            foreach (var f in run["f"]!.AsArray().OfType<JsonObject>())
            {
                PullBench.Pulled[] loads = [.. f["pulled"]!.AsArray().Select(Kept).OfType<PullBench.Pulled>()];
                if (loads.Length < 4) continue;
                // where a best load itself did not reach the compression, the grid's best stands for it
                PullBench.Pulled? Own(int n) => Kept(f["own"]?[n]) is { Compressed: true } q ? q : null;
                list.Add(new(run, Enum.Parse<PullPlane>((string)run["plane"]!), (double)f["f"]!, PullBench.Lattice.Of((bool)run["smith"]!, (double)run["z0"]!, loads), loads,
                    Own(0) ?? loads.MaxBy(l => l.Watts)!, Own(1) ?? loads.MaxBy(l => l.Efficiency)!, Own(2), ReviewStep.Pair(f["load"]![0])));
            }
        return list;
    }

    private static readonly string[] Columns = ["Plane", "f0", "Load", "Z, Ω", "Pout, dBm", "Eff., %", "Gain, dB", "AM-PM, °", "Zin, Ω", "VSWR to design"];

    internal static (string[] Columns, string[][] Rows) Rows(IEnumerable<Drawn> results)
    {
        var rows = new List<string[]>();
        foreach (var d in results)
        {
            // a class C device is off at small signal, so there is no phase to count from
            bool off = (string?)d.Run["tag"] == "peak" && d.Run["vgs"] is null;
            void Row(string label, PullBench.Pulled? q, bool first)
            {
                string[] head = first ? [d.What, Designer.Fq(d.F)] : ["", ""];
                rows.Add(q is null ? [.. head, label, Z(d.Design), "does not get there", "", "", "", "", ""]
                    : [.. head, label, Z(q.Z), F(Dbm(q.Watts)), F(q.Efficiency), F(q.Gain), off ? "–" : F(q.AmPm, "0"), Z(q.Input), label == "Design" ? "" : F(Vswr(q.Z, d.Design), "0.00")]);
            }
            Row("Most power", d.Power, true);
            Row("Most efficiency", d.Efficient, false);
            Row("Design", d.Own, false);
        }
        return (Columns, [.. rows]);
    }

    public static void Show(Inputs inp, Heavy h, Phase4 p4, JsonNode? id, JsonNode? state, JsonObject ro, JsonObject steps, JsonObject enabled, JsonObject views, List<double> payload)
    {
        var pull = inp.Pull;
        enabled["pull"] = pull.On;
        enabled["pullVgs"] = pull.Bias == "Typed";
        enabled["pullList"] = pull.Frequencies == "List";
        enabled["pullH2"] = pull.Harmonics == "Typed";
        enabled["pullH3"] = pull.Harmonics == "Typed";
        enabled["pullBackoff"] = pull.Matched;
        ro["pullTable"] = Designer.Table([""], [""], []);
        steps["pull"] = "notStarted";
        if (!pull.On) { ro["pullInfo"] = "Off. Tick Load-pull to use it."; return; }
        string time = $"About {Minutes(1 + 2.5 * Asks(inp).Length * Frequencies(inp, p4).Length * (pull.Matched ? 1.7 : 1))}.";
        if (state?["pull"] is not JsonObject made) { ro["pullInfo"] = $"Not run. {time}"; return; }
        bool same = Source(inp, h, p4, id, state, null) is { } of && of.Design == (string?)made["design"], asked = (string?)made["asked"] == Asked(inp);
        var results = Results(state);
        double comp = (double)made["comp"]!;
        var said = new List<string> { !same ? $"The design has changed. Run again. {time}" : !asked ? $"The settings have changed. Run again. {time}" : $"At {F(comp, "0.#")} dB compression, on {((string?)made["on"] == EmStep.On3dEm ? "3D EM" : "equations")}; took {Minutes((double)made["seconds"]! / 60)}." };
        foreach (var run in made["runs"]!.AsArray().OfType<JsonObject>())
        {
            string grid = (string)run["grid"]!;
            int left = PullText.LeftOut(grid);
            int uncompressed = run["f"]!.AsArray().Sum(f => (int)f!["short"]!);
            said.Add($"{(string)run["what"]!}: {PullText.Said(grid)}{(left > 0 ? $"; {left} loads with R ≤ 0 left out" : "")}{(uncompressed > 0 ? $"; {uncompressed} did not reach {F(comp, "0.#")} dB" : "")}.");
        }
        foreach (var d in results.Where(d => d.Plane != PullPlane.Connector))
            if (d.Own is { } own)
                said.Add($"{d.What}, {Designer.Fq(d.F)}: the design's load gives {F(Dbm(d.Power.Watts) - Dbm(own.Watts))} dB less than the most power and {F(d.Efficient.Efficiency - own.Efficiency)} points less than the most efficiency.");
        if (results.Any(d => d.Plane == PullPlane.Die)) said.Add("Die: the device alone, without the coupling between gate and drain wires, so it compresses in another state than in the package.");
        if (Measured(state, results, inp) is var measured && measured.Said.Length > 0) said.Add(measured.Said);
        ro["pullInfo"] = string.Join("\n", said);
        var (columns, rows) = Rows(results);
        ro["pullTable"] = Designer.Table(columns, [.. columns.Select(_ => "")], rows);
        steps["pull"] = same && asked ? "good" : "attention";
        if (!same) return;

        double shown = results.Count == 0 ? 0 : results.Select(d => d.F).Distinct().MinBy(f => Math.Abs(f - inp.F));
        foreach (var d in results.Where(d => d.F == shown))
        {
            int device = d.Plane == PullPlane.Connector || inp.OnePath ? 0 : (string)d.Run["tag"]! == "peak" ? 1 : 0;
            string key = $"pull{(inp.OnePath ? "One" : "")}{d.Plane}", suffix = inp.OnePath ? "" : device.ToString(CultureInfo.InvariantCulture);
            var (smith, z0) = Kind(inp, d);
            views[key + "S" + suffix] = Chart(d, smith, z0, comp, gain: false, d.Plane == measured.Over?.Plane ? measured.Over : null, inp, payload);
            views[key + "F" + suffix] = Chart(d, smith, z0, comp, gain: true, null, inp, payload);
        }
    }

    private static string Minutes(double m) => m < 1.5 ? "a minute" : $"{F(m, "0")} minutes";

    /// <summary>What a measured load-pull shows beside the pulled one: its loads within 1 dB of its most power and 5 points of its most efficiency, at the same compression and scaled to the design's device.</summary>
    private sealed record Seen(PullPlane Plane, Complex[] Power, double Dbm, Complex[] Efficient, double Efficiency);

    /// <summary>The measured load-pull read into the design, where it is of the plane, frequency and bias pulled; otherwise what differs.</summary>
    private static (Seen? Over, string Said) Measured(JsonNode? state, IReadOnlyList<Drawn> results, Inputs inp)
    {
        if (state?["loadpull"] is not JsonObject lp || lp["loads"] is not JsonArray { Count: > 0 } loads || results.Count == 0) return (null, "");
        string file = Path.GetFileName((string?)lp["file"] ?? "the measured file"), plane = ((string?)lp["plane"] ?? "").ToLowerInvariant();
        var differs = new List<string>();
        var at = results.Where(d => plane.Contains(PullBench.Said(d.Plane), StringComparison.Ordinal) && d.Plane != PullPlane.Connector).ToList();
        if (plane.Length == 0) differs.Add("it names no plane"); else if (at.Count == 0) differs.Add($"its plane is {plane}");
        if ((double?)lp["f"] is not { } f) differs.Add("it names no frequency"); else if (!results.Any(d => Math.Abs(d.F / f - 1) < 0.01)) differs.Add($"it is at {Designer.Fq(f)}");
        double? gate = at.Select(d => (double?)d.Run["bias"]).FirstOrDefault(v => v is not null);
        if ((double?)lp["vgs"] is not { } vg) differs.Add("it names no gate bias"); else if (gate is { } ours && Math.Abs(vg - ours) > 0.05) differs.Add($"its gate is at {F(vg, "0.00")} V, not {F(ours, "0.00")} V");
        if (differs.Count > 0 || at.Count == 0) return (null, $"{file} is not drawn: {string.Join(", ", differs)}.");
        double comp = (double)state!["pull"]!["comp"]!, wide = (double?)at[0].Run["mm"] ?? 0, scale = wide > 0 && (double?)lp["mm"] is > 0 and var mm ? mm / wide : 1;
        double[] A(JsonNode? n) => ReviewStep.Doubles(n);
        var got = loads.Select(l => (Z: ReviewStep.Pair(l!["z"]) * scale, G: A(l["gt"]), W: A(l["w"]), E: A(l["de"]))).Where(l => l.G.Length > 1)
            .Select(l => PullBench.At(l.Z, comp, l.G, [.. l.W.Select(w => w / scale)], l.E, new double[l.G.Length], new Complex[l.G.Length])).Where(q => q is { Compressed: true }).Select(q => q!).ToList();
        if (got.Count == 0) return (null, $"{file} is not drawn: none of its loads reach {F(comp, "0.#")} dB compression.");
        double top = got.Max(q => Dbm(q.Watts)), eff = got.Max(q => q.Efficiency);
        return (new(at[0].Plane, [.. got.Where(q => Dbm(q.Watts) >= top - 1).Select(q => q.Z)], top, [.. got.Where(q => q.Efficiency >= eff - 5).Select(q => q.Z)], eff),
            $"{file}: drawn over{(Math.Abs(scale - 1) > 0.001 ? $", scaled by width to {F(wide, "0.#")} mm" : "")}; its most is {F(top)} dBm and {F(eff)} %.");
    }

    private static readonly (double Down, double Opacity)[] Powers = [(0.5, 1), (1, 0.8), (2, 0.6), (3, 0.45)], Effs = [(2, 1), (5, 0.8), (10, 0.6), (15, 0.45)];

    /// <summary>One line of a picture: its loads, Ω, and how it looks, in the plot's own words.</summary>
    private sealed record Trace(Complex[] Z, JsonObject Look);

    /// <summary>One plane's picture: power and efficiency below their most, or the gain; with the loads found and what the design presents.</summary>
    private static List<Trace> Traces(Drawn d, bool gain, Seen? measured, Inputs inp)
    {
        var traces = new List<Trace>();
        void Add(Complex[] z, string label, string color, double width = 1.2, double opacity = 1, string? glyph = null, double size = 4)
        {
            if (z.Length == 0) return;
            var t = new JsonObject { ["label"] = label, ["color"] = color, ["width"] = width };
            if (opacity < 1) t["opacity"] = Math.Round(opacity, 2);
            if (glyph is not null) (t["glyph"], t["glyphsize"], t["glyphcolor"]) = (glyph, size, color);
            traces.Add(new(z, t));
        }
        // points without a line through them: each stands between two gaps
        void Dots(Complex[] z, string label, string color) => Add([.. z.SelectMany(q => new[] { q, new Complex(double.NaN, double.NaN) })], label, color, 0, 0.6, "circle", 2);
        var (p, e) = (d.Power, d.Efficient);
        if (!gain)
        {
            double top = Math.Max(Dbm(d.Loads.Max(l => l.Watts)), Dbm(p.Watts)), most = Math.Max(d.Loads.Max(l => l.Efficiency), e.Efficiency);
            foreach (var (down, opacity) in Powers) Add(d.Lattice.Contour(l => Dbm(l.Watts), top - down), $"{F(top - down)} dBm", "blue", opacity: opacity);
            foreach (var (down, opacity) in Effs) Add(d.Lattice.Contour(l => l.Efficiency, most - down), $"{F(most - down, "0")} %", "red", opacity: opacity);
        }
        else
        {
            double top = Math.Floor(2 * d.Loads.Max(l => l.Gain)) / 2;
            for (int k = 0; k < 6; k++) Add(d.Lattice.Contour(l => l.Gain, top - k), $"{F(top - k)} dB", "green", opacity: 1 - 0.13 * k);
        }
        if (measured is not null)
        {
            Dots(measured.Power, $"Measured, {F(measured.Dbm - 1)} dBm and up", "blue");
            Dots(measured.Efficient, $"Measured, {F(measured.Efficiency - 5, "0")} % and up", "red");
        }
        Add([p.Z], $"Most power, {F(Dbm(p.Watts))} dBm", "blue", glyph: "square");
        Add([e.Z], $"Most efficiency, {F(e.Efficiency)} %", "red", glyph: "triangle");
        Complex[] Of(string key) => [.. (d.Run[key] as JsonArray ?? []).Select(ReviewStep.Pair).Where(z => z.Real > 0)];
        Complex[] peak = Of("peak"), backoff = Of("backoff");
        if (d.Plane == PullPlane.Connector) Add([50], "50 Ω", "black", glyph: "circle");
        else
        {
            Add(Of("path"), "Design, over drive", "gray", 1);
            if (backoff.Length != peak.Length || backoff.Zip(peak).Any(q => Vswr(q.First, q.Second) > 1.05)) Add(backoff, $"Design {F(inp.OboDb, "0.#")} dB down, band", "orange", glyph: "circle", size: 3);
            Add(peak, "Design at peak, band", "black", glyph: "circle", size: 3);
        }
        return traces;
    }

    /// <summary>The lines as a plot draws them: a Smith chart breaks at a gap, a plot joins across it, so there each piece is a line, the first with the legend's entry.</summary>
    private static IEnumerable<Trace> Pieces(List<Trace> traces, bool smith)
    {
        foreach (var t in traces)
        {
            if (smith || t.Z.All(q => double.IsFinite(q.Real))) { yield return t; continue; }
            bool dots = (double)t.Look["width"]! == 0;
            var piece = new List<Complex>();
            bool first = true;
            foreach (var q in t.Z.Append(new(double.NaN, double.NaN)))
            {
                if (double.IsFinite(q.Real)) { piece.Add(q); continue; }
                if (piece.Count == 0 || dots) continue;
                var look = (JsonObject)t.Look.DeepClone();
                if (!first) look["legend"] = "off";
                yield return new([.. piece], look);
                piece.Clear();
                first = false;
            }
            if (dots && piece.Count > 0) yield return new([.. piece], t.Look);
        }
    }

    /// <summary>What an impedance plot has to show: the grid and every load marked on it.</summary>
    private static (double, double, double, double) Extent(Drawn d)
    {
        Complex[] marks = [.. d.Loads.Select(l => l.Z), d.Power.Z, d.Efficient.Z, d.Design];
        double x0 = marks.Min(z => z.Real), x1 = marks.Max(z => z.Real), y0 = marks.Min(z => z.Imaginary), y1 = marks.Max(z => z.Imaginary);
        return (Math.Max(0, Math.Floor(2 * x0) / 2), Math.Ceiling(2 * x1) / 2, Math.Floor(y0), Math.Ceiling(y1));
    }

    private static string Title(Drawn d) => d.Plane == PullPlane.Connector ? "Load mismatch at the connector" : $"{d.What}, load looking away from the device";

    private static JsonObject Chart(Drawn d, bool smith, double z0, double comp, bool gain, Seen? measured, Inputs inp, List<double> payload)
    {
        var data = new PlotData(payload);
        var traces = new JsonArray();
        foreach (var (n, t) in Pieces(Traces(d, gain, measured, inp), smith).Index())
        {
            string name = "T" + n, axis = "R" + n;
            if (smith) data.Axis(axis, "", [.. Enumerable.Range(0, t.Z.Length).Select(i => (double)i)]).Cx(name, [axis], [.. t.Z.Select(q => (q - z0) / (q + z0))]);
            else data.Axis(axis, "Ω", [.. t.Z.Select(q => q.Real)]).Real(name, [axis], [.. t.Z.Select(q => q.Imaginary)], "Ω");
            t.Look["cube"] = name;
            traces.Add(t.Look);
        }
        var plot = new JsonObject
        {
            ["title"] = $"{Title(d)}; {Designer.Fq(d.F)}, {(gain ? "gain" : "power and efficiency")} at {F(comp, "0.#")} dB{(smith ? $"; {N(z0)} Ω chart" : "")}",
            ["x"] = new JsonObject { ["label"] = smith ? " " : "R (Ω)" }, ["traces"] = traces,
        };
        plot["legend"] = "Below";
        plot["y"] = new JsonObject { ["label"] = smith ? " " : "X (Ω)" };
        if (!smith)
        {
            var (x0, x1, y0, y1) = Extent(d);
            (plot["x"]!["min"], plot["x"]!["max"], plot["y"]!["min"], plot["y"]!["max"]) = (x0, x1, y0, y1);
        }
        var view = data.View(plot);
        view["chart"] = smith ? "smith" : "plot";
        return view;
    }

    /// <summary>A plane as the plane's row draws it: a Smith chart or not, and the chart's reference.</summary>
    private static (bool Smith, double Z0) Kind(Inputs inp, Drawn d)
    {
        var row = inp.Pull.Rows.FirstOrDefault(r => r.Plane == d.Plane);
        return (row?.SmithPlot ?? d.Lattice.Smith, double.TryParse(row?.Z0, NumberStyles.Float, CultureInfo.InvariantCulture, out double typed) && typed > 0 ? typed : (double)d.Run["z0"]!);
    }

    /// <summary>A report's slides of the last run, where it was of the design as it is: a title, a line, the plot's argument lists and the table.</summary>
    internal static List<(string Title, string Line, List<string> Power, List<string> Gain, string[] Columns, string[][] Rows, string On)> Slides(Inputs inp, Heavy h, Phase4 p4, JsonNode? id, JsonNode? state)
    {
        var slides = new List<(string, string, List<string>, List<string>, string[], string[][], string)>();
        if (!inp.Pull.On || state?["pull"] is not JsonObject made) return slides;
        var was = inp.Pull;
        inp.Pull = was with { On3d = (string?)made["on"] == EmStep.On3dEm };
        bool same = Source(inp, h, p4, id, state, null) is { } of && of.Design == (string?)made["design"];
        inp.Pull = was;
        if (!same) return slides;
        var results = Results(state);
        var over = Measured(state, results, inp).Over;
        double comp = (double)made["comp"]!;
        foreach (var (n, d) in results.Index())
        {
            var (smith, z0) = Kind(inp, d);
            List<string> Plot(bool gain)
            {
                var argv = new List<string>();
                foreach (var (k, t) in Pieces(Traces(d, gain, d.Plane == over?.Plane ? over : null, inp), smith).Index())
                {
                    string file = Path.Combine(Designer.Staging!, $"report-pull{n}{(gain ? "g" : "p")}{k}.npy");
                    if (smith) Npy.WriteComplex(file, "i", "", [.. Enumerable.Range(0, t.Z.Length).Select(i => (double)i)], "g", [.. t.Z.Select(q => (q - z0) / (q + z0))]);
                    else Npy.Write(file, "R", "Ω", [.. t.Z.Select(q => q.Real)], ("g", [.. t.Z.Select(q => q.Imaginary)]));
                    if (argv.Count == 0) argv.AddRange(smith ? ["plot", file, "--type", "smith"] : ["plot", file]);
                    argv.AddRange(["--trace", $"file={file},cube=g," + string.Join(",", t.Look.Select(q => $"{q.Key}={(q.Key == "label" ? $"\"{(string?)q.Value}\"" : q.Value!.ToString())}"))]);
                }
                var (x0, x1, y0, y1) = Extent(d);
                argv.AddRange(smith ? ["--xlabel", " ", "--ylabel", " "] : ["--xlabel", "R, Ω", "--ylabel", "X, Ω", "--x", $"{N(x0)}:{N(x1)}", "--y", $"{N(y0)}:{N(y1)}"]);
                argv.AddRange(["--legend", "below"]);
                return argv;
            }
            string harmonics = d.Plane == PullPlane.Connector ? "" : inp.Pull.Harmonics switch { "Typed" => " 2f0 and 3f0 are held as typed.", "50 Ω" => " 2f0 and 3f0 are held at 50 Ω.", _ => " 2f0 and 3f0 are held as the design presents them." };
            string lost = d.Own is { } own ? $" The design's load gives {F(Dbm(d.Power.Watts) - Dbm(own.Watts))} dB less than the most power and {F(d.Efficient.Efficiency - own.Efficiency)} points less than the most efficiency." : "";
            var (columns, rows) = Rows([d]);
            slides.Add((d.Plane == PullPlane.Connector ? $"Load-pull: load mismatch at the connector, {Designer.Fq(d.F)}" : $"Load-pull: {d.What}, {Designer.Fq(d.F)}",
                $"At {F(comp, "0.#")} dB compression; loads look away from the device{(smith ? $"; {N(z0)} Ω chart" : "")}.{harmonics}{lost}", Plot(false), Plot(true), columns[2..], [.. rows.Select(r => r[2..])], (string?)made["on"] ?? ""));
        }
        return slides;
    }
}

/// <summary>A written grid in words, and how many of its points had no resistance.</summary>
internal static class PullText
{
    private static (string Kind, Dictionary<string, string> Of) Read(string grid)
    {
        var m = Regex.Match(grid, @"^(\w+)\((.*)\)$");
        return (m.Groups[1].Value, m.Groups[2].Value.Split(',').Where(p => !p.StartsWith("Also", StringComparison.Ordinal)).Select(p => p.Split('=', 2)).ToDictionary(p => p[0], p => p[1]));
    }
    private static double D(string v) => double.Parse(v, CultureInfo.InvariantCulture);

    public static string Said(string grid)
    {
        var (kind, of) = Read(grid);
        string Range(string v) => v.Split(':') is var p ? $"{p[0]} to {p[2]} Ω in {p[1]} Ω" : v;
        return kind == "rect" ? $"R {Range(of["R"])}, X {Range(of["X"])}" : $"reflection within {of["R"]} of {of["C"].Replace("*", "")} Ω, on {of["Z0"]} Ω";
    }

    public static int LeftOut(string grid)
    {
        var (kind, of) = Read(grid);
        if (kind == "rect")
        {
            double[] r = [.. of["R"].Split(':').Select(D)], x = [.. of["X"].Split(':').Select(D)];
            int across = (int)Math.Round((x[2] - x[0]) / x[1]) + 1;
            return across * Enumerable.Range(0, (int)Math.Round((r[2] - r[0]) / r[1]) + 1).Count(k => r[0] + k * r[1] <= 1e-9);
        }
        double z0 = D(of["Z0"]), radius = D(of["R"]);
        int n = (int)D(of["N"]), left = 0;
        var c = LoadPullStep.Typed(of["C"])!.Value;
        var g = (c - z0) / (c + z0);
        for (int i = 0; i < n; i++)
            for (int j = 0; j < n; j++)
            {
                var d = new Complex(-radius + 2 * radius * i / (n - 1), -radius + 2 * radius * j / (n - 1));
                if (d.Magnitude <= radius * (1 + 1e-9) && (g + d).Magnitude >= 1) left++;
            }
        return left;
    }
}
