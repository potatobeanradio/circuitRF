// The Review step: what the report says about the loads, the combiner and the stability, looked at before the report is written. It and the
// report ask for the same runs, so the numbers are the same and a run made for one is not made again for the other.
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign.Plugin;

internal static partial class ReviewStep
{
    private static string F(double v, string fmt) => double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "—";
    private static readonly Dictionary<string, Npy> _runs = [];

    [GeneratedRegex("File=\"([^\"]+)\"")] private static partial Regex Files();

    /// <summary>A simulation of <paramref name="cnl"/>, or the result of the same one made earlier in this session: the same text, with none of the
    /// files it reads written since.</summary>
    /// <param name="partial">Drives that did not converge are left out, as NaN, instead of failing the run.</param>
    internal static Npy? Run(Inputs inp, JsonNode? id, string cnl, string stem, JsonArray messages, bool partial = false)
    {
        string At(string file) => Path.GetFullPath(file, Designer.Workspace ?? Designer.Staging!);
        var stamps = Files().Matches(cnl).Select(m => m.Groups[1].Value).Append(inp.PcbTech).Where(f => f.Length > 0).Distinct().Select(f => $"{f}|{File.GetLastWriteTimeUtc(At(f)).Ticks}");
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(cnl + "\n" + partial + string.Join('\n', stamps))));
        if (_runs.TryGetValue(key, out var made)) { Designer.OnBar([]); return made; }
        if (TuneStep.Run(inp, id, cnl, stem, messages, "Simulate", partial) is not { } npy) return null;
        if (_runs.Count >= 24) _runs.Clear();
        return _runs[key] = npy;
    }

    // ── what is worked out, for the page and for the report ────────────────────

    /// <summary>The main device's loadline with the peaking device off and near full power, and the peaking device's near full power; null with why.</summary>
    internal static (Loadlines.State[]? States, string? Why) States(Inputs inp, JsonNode? id, string cnl, double[] fs, double from, double to, JsonArray messages, bool partial = false)
    {
        double most = from + 0.78 * (to - from);
        Designer.Stage("Loadlines", from, most);
        if (Loadlines.Bench(cnl, fs[fs.Length / 2]) is not { } bench) return (null, $"Loadlines need fitted transistor models (.cmodel){(inp.OnePath ? "" : " for both devices")}.");
        if (Run(inp, id, bench, "pa-report-drives", messages, partial) is not { } drives) return (null, null);
        try
        {
            var (off, full) = Loadlines.Pick(drives, inp.OnePath ? inp.AveragePower : null);
            Designer.Stage("Loadlines", most, to);
            if (Run(inp, id, Loadlines.Bench(cnl, fs, off, full), "pa-report-loadline", messages, partial: true) is not { } npy) return (null, null);
            // the drives between the two only lead from one to the other, so one of them lost is no loss
            double[] p = npy.Reals("Pout_W").Values;
            int drives1 = p.Length / fs.Length;
            foreach (int b in Enumerable.Range(0, fs.Length))
                if (!double.IsFinite(p[b * drives1]) || !double.IsFinite(p[(b + 1) * drives1 - 1]))
                {
                    messages.Add(Designer.Msg("warning", $"Loadlines: harmonic balance did not converge at {fs[b] / 1e6:0} MHz."));
                    return (null, "The loadlines could not be drawn.");
                }
            return (Loadlines.Of(cnl, npy, fs.Length, call => Designer.Host!(id, call)), null);
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or KeyNotFoundException)
        {
            messages.Add(Designer.Msg("warning", $"Loadlines: {e.Message}"));
            return (null, "The loadlines could not be drawn.");
        }
    }

    /// <summary>The main's and the peaking's phase from channel to combining node; null with why.</summary>
    internal static (Phasing.PathPhase[]? Paths, string? Why) Phases(Inputs inp, JsonNode? id, string cnl, double f0, Loadlines.State[] all, double from, double to, JsonArray messages)
    {
        Designer.Stage("Phase to the combining node", from, to, 2);
        var paths = new Phasing.PathPhase[2];
        try
        {
            for (int k = 0; k < inp.Paths.Count; k++)
            {
                if (Run(inp, id, Phasing.Bench(cnl, k, all[1].Device, all[2].Device, 0.8 * f0, 1.2 * f0, 121), $"pa-report-phase{k}", messages) is not { } npy) return (null, null);
                var (f, s) = npy.SMatrix("S", 2);
                if (f.Length != s.Count) f = Evaluator.Linspace(0.8 * f0, 1.2 * f0, s.Count);
                paths[k] = Phasing.Of(f, s, all[k + 1].Phasors);
            }
            return (paths, null);
        }
        catch (ArgumentException e)
        {
            messages.Add(Designer.Msg("warning", $"Phase to the combining node: {e.Message}"));
            return (null, "The combiner's phase could not be worked out.");
        }
    }

    /// <summary>One path of the amplifier as a two-port on the board, small signal: μ and μ′ over frequency and what follows from them.</summary>
    /// <param name="Path">0 for the main.</param>
    /// <param name="Other">The other path is connected, and off.</param>
    /// <param name="Gain">The least in the band, dB.</param>
    /// <param name="Stands">The VSWR both ports can have at once without an oscillation.</param>
    internal sealed record PathRun(string Name, int Path, bool Other, double[] F, (double Load, double Source)[] Mu, double Least, double At, double Gain, double Stands, (double Db, double At) Loss);

    internal static PathRun[]? Paths(Inputs inp, JsonNode? id, string cnl, double f0, double lo, double hi, double from, double to, JsonArray messages)
    {
        const double Off = -10;
        Designer.Stage("Stability of each path", from, to, 3);
        var runs = new List<PathRun>();
        foreach (var (name, path, other, main, peak) in new[] { ("Main, peaking disconnected", 0, false, inp.First.Vgs, Off), ("Main, peaking connected and off", 0, true, inp.First.Vgs, inp.Peaking.Vgs), ("Peaking, main disconnected", 1, false, Off, inp.First.Vgs) })
        {
            string bench;
            try { bench = PathStability.Bench(cnl, path, other, main, peak, 1e7, 2 * f0, 1200); }
            catch (ArgumentException e) { messages.Add(Designer.Msg("warning", "Each path's stability on the board: " + e.Message)); return null; }
            if (Run(inp, id, bench, $"pa-report-path{runs.Count}", messages) is not { } npy) return null;
            var (f, s) = npy.SMatrix("S", 2);
            if (f.Length != s.Count) f = Evaluator.Linspace(1e7, 2 * f0, s.Count);
            var (least, at) = TuneStep.Steadiness(f, s);
            runs.Add(new(name, path, other, f, [.. s.Select(TuneStep.Mu)], least, at, f.Zip(s).Where(q => q.First >= lo && q.First <= hi).Min(q => 20 * Math.Log10(q.Second[1, 0].Magnitude)), TuneStep.Withstands(s), TuneStep.InputLoss(f, s)));
        }
        return [.. runs];
    }

    /// <summary>What a gate pad looks back into with the transistors out: its wires, the package, the board and its splitter.</summary>
    internal sealed record GateSource(string Name, double[] F, Complex[] Z)
    {
        public Complex At(double f)
        {
            int i = Math.Clamp(Array.FindIndex(F, x => x >= f), 1, F.Length - 1);
            return Z[i - 1] + (Z[i] - Z[i - 1]) * (f - F[i - 1]) / (F[i] - F[i - 1]);
        }

        /// <summary>Where it is lowest round the second harmonic, Hz; null when it has no low there.</summary>
        public double? Lowest(double f0)
        {
            int[] dips = [.. Enumerable.Range(1, F.Length - 2).Where(i => F[i] > 1.4 * f0 && Z[i].Magnitude < Z[i - 1].Magnitude && Z[i].Magnitude <= Z[i + 1].Magnitude)];
            return dips.Length == 0 ? null : F[dips.MinBy(i => Z[i].Magnitude)];
        }

        /// <summary>The part of the sweep between two frequencies, ends included.</summary>
        public (double[] F, Complex[] Z) Between(double from, double to)
        {
            double[] f = [from, .. F.Where(x => x > from && x < to), to];
            return (f, [.. f.Select(At)]);
        }
    }

    /// <summary>Each gate's source from under the band to past the second harmonic, main then peaking.</summary>
    internal static GateSource[]? GateSources(Inputs inp, JsonNode? id, string cnl, string product, double lo, double hi, JsonArray messages)
    {
        double from = 0.8 * lo, to = 3 * hi;
        const int N = 801;
        if (Run(inp, id, BasebandBench.Network(cnl, product, false, from, to, N), "pa-report-gates", messages) is not { } npy) return null;
        string[] pads = BasebandBench.Pads(inp.Paths.Select(q => q.Path));
        double[] f = [.. Enumerable.Range(0, N).Select(i => from * Math.Pow(to / from, i / (N - 1.0)))];
        var z = npy.SMatrix("S", pads.Length).S.Select(BasebandBench.Impedance).ToArray();
        return [.. inp.Paths.Select(q => new GateSource(q.Path.Label, f, [.. z.Select(v => v[Array.IndexOf(pads, "G" + q.Path.Upper)])]))];
    }

    /// <summary>The chart a gate's source is drawn on, Ω: the largest that keeps the fundamental off its left edge, as the second harmonic is at the rim on any.</summary>
    internal static double GateReference(IEnumerable<Complex> f0) => ((double[])[10, 5, 2]).FirstOrDefault(z => f0.All(v => ((v - z) / (v + z)).Magnitude < 0.8), 1);

    // ── the page ────────────────────────────────────────────────────────────────

    /// <summary>The drive-up bench of the packaged design as it stands, on its board where that is cut.</summary>
    internal static (string Cnl, string Product, bool Board)? Bench(Inputs inp, Heavy h, Phase4 p4, Phase4In q, JsonNode? id, JsonNode? state)
    {
        try
        {
            if (ModuleStep.On(inp))
                return ModuleStep.Cells(inp, CircuitStep.Spec(inp, p4, q)) is var own && PaModule.Product(CircuitStep.Name(inp)) is var module ? (own.First(c => c.Name == module + "_driveup").Cnl, module, true) : null;
            if (Networks.PackagedPlan(inp, h, id) is not { } plan) return null;
            var cells = PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, plan, CircuitStep.Spec(inp, p4, q)));
            string product = cells.First(c => c.Role == "product").Name;
            return cells.FirstOrDefault(c => c.Name == CircuitStep.Name(inp) + "_board_driveup") is { } on ? (on.Cnl, product, true)
                : cells.FirstOrDefault(c => c.Name == product + "_driveup") is { } bare ? (bare.Cnl, product, false) : null;
        }
        catch (ArgumentException) { return null; }
    }

    internal static JsonArray Numbers(IEnumerable<double> v) => new([.. v.Select(x => double.IsFinite(x) ? (JsonNode?)JsonValue.Create(double.Parse(x.ToString("G5", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)) : null)]);
    internal static JsonArray Pair(Complex z) => Numbers([z.Real, z.Imaginary]);
    internal static double[] Doubles(JsonNode? n) => [.. (n as JsonArray ?? []).Select(v => (double?)v ?? double.NaN)];
    internal static Complex Pair(JsonNode? n) => Doubles(n) is [var re, var im] ? new(re, im) : new(double.NaN, double.NaN);

    /// <summary>The Simulate button: the state's <c>review</c>, or null where nothing was worked out.</summary>
    public static JsonObject? Act(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonArray messages)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Simulate works inside circuitRF.")); return null; }
        var p4 = Networks.Compute(inp, h, state);
        if (Bench(inp, h, p4, InputStep.Compute(inp, p4, state), id, state) is not { } bench) { messages.Add(Designer.Msg("error", "Simulate needs a package and a designed input.")); return null; }
        double lo = p4.Spec.Low, hi = p4.Spec.High, f0 = (lo + hi) / 2;
        double[] fs = [lo, f0, hi];
        var made = new JsonObject { ["design"] = CircuitStep.DesignOf(bench.Cnl), ["f"] = Numbers(fs), ["dieC"] = Loadlines.DieC(bench.Cnl), ["dies"] = Loadlines.DiesSaid(bench.Cnl) };

        var (all, why) = States(inp, id, bench.Cnl, fs, 0.01, 0.6, messages, partial: true);
        if (all is null)
        {
            if (why is not null && messages.Count == 0) messages.Add(Designer.Msg("warning", why));
            return null;
        }
        made["states"] = new JsonArray([.. all.Select(s => (JsonNode)new JsonObject
        {
            ["dbm"] = Math.Round(s.Dbm, 2), ["v"] = Numbers(s.V), ["a"] = Numbers(s.A.Select(a => a * s.Mm)), ["loads"] = new JsonArray([.. s.Loads.Select(l => (JsonNode)new JsonArray([.. l.Select(z => (JsonNode)Pair(z))]))]),
        })]);
        int finals = Loadlines.Reads(inp.OnePath, false).Length;
        // every other volt of the curves is enough to draw them
        made["iv"] = new JsonArray([.. Enumerable.Range(1, finals - 1).Select(k => all[k]).Concat(all.Skip(finals + 1)).Select(s => (JsonNode)new JsonObject
        {
            ["v"] = Numbers(s.GridV.Where((_, i) => i % 2 == 0)), ["low"] = s.Lowest, ["high"] = s.Top, ["a"] = new JsonArray([.. s.Curves.Select(c => (JsonNode)Numbers(c.Where((_, i) => i % 2 == 0).Select(a => a * s.Mm)))]),
        })]);

        if (!inp.OnePath && all[1].Phasors.Node is not null && Phases(inp, id, bench.Cnl, f0, all, 0.6, 0.68, messages).Paths is { } paths)
        {
            var kind = Phasing.Classify(paths[0].At, paths[1].At);
            made["phase"] = new JsonObject
            {
                ["name"] = kind.Name, ["turns"] = Numbers([kind.Main, kind.Peaking]), ["at"] = Numbers(paths.Select(p => p.At)), ["over"] = Numbers([kind.MainOver, kind.PeakingOver]),
                ["fs"] = Numbers(paths[0].F), ["main"] = Numbers(paths[0].S), ["peak"] = Numbers(paths[1].S),
            };
        }

        if (bench.Board)
        {
            if (GateSources(inp, id, bench.Cnl, bench.Product, lo, hi, messages) is { } gates)
                made["gates"] = new JsonArray([.. gates.Select((g, k) => (JsonNode)new JsonObject
                {
                    ["name"] = g.Name, ["on"] = inp.Second(inp.Paths[k].Path.Id) is not null, ["f"] = Numbers(g.F.Where((_, i) => i % 2 == 0)),
                    ["r"] = Numbers(g.Z.Where((_, i) => i % 2 == 0).Select(z => z.Real)), ["x"] = Numbers(g.Z.Where((_, i) => i % 2 == 0).Select(z => z.Imaginary)),
                })]);
            static JsonObject Mu(string name, double[] f, (double Load, double Source)[] mu, (double Db, double At) loss)
            {
                // a dip between two kept points stays: the lower of each two
                int[] keep = [.. Enumerable.Range(0, mu.Length / 2).Select(i => mu[2 * i].Load <= mu[2 * i + 1].Load ? 2 * i : 2 * i + 1)];
                return new()
                {
                    ["name"] = name, ["f"] = Numbers(keep.Select(i => f[i])), ["load"] = Numbers(keep.Select(i => mu[i].Load)), ["source"] = Numbers(keep.Select(i => mu[i].Source)),
                    ["least"] = Math.Round(mu.Min(m => Math.Min(m.Load, m.Source)), 3), ["loss"] = double.IsFinite(loss.Db) ? Math.Round(loss.Db, 2) : null,
                };
            }
            if (!inp.OnePath && Paths(inp, id, bench.Cnl, f0, lo, hi, 0.68, 0.84, messages) is { } each) made["paths"] = new JsonArray([.. each.Select(p => (JsonNode)Mu(p.Name, p.F, p.Mu, p.Loss))]);
            Designer.Stage(inp.OnePath ? "Stability" : "Stability of the full Doherty", 0.84, 0.94, inp.BiasStates.Length);
            if (ReportStep.Whole(inp, id, bench.Cnl, f0, messages) is { } whole) made["whole"] = new JsonArray([.. whole.Select(w => (JsonNode)Mu(w.Name, w.Run.F, w.Run.Both, w.Run.Loss))]);
            Designer.Stage("Baseband impedance", 0.94, 1);
            if (ReportStep.TransistorsOut(inp, id, bench.Cnl, bench.Product, messages) is { } zs)
                made["baseband"] = new JsonArray([.. zs.Select(z => (JsonNode)new JsonObject { ["f"] = Numbers(z.F), ["ohms"] = Numbers(z.Ohms), ["first"] = z.First is { } r ? Numbers([r.F, r.Ohms]) : null })]);
        }
        return new JsonObject { ["review"] = made };
    }

    /// <summary>The page's table, its line of text, its step's state and its pictures, from the last Simulate; without colour and without pictures once the
    /// design is another.</summary>
    public static void Show(Inputs inp, Heavy h, Phase4 p4, Phase4In q, JsonNode? id, JsonNode? state, JsonObject ro, JsonObject steps, JsonObject views, List<double> payload)
    {
        // the board as it was placed, whether or not anything was simulated
        string board = CircuitStep.Name(inp) + "_board";
        if (state?["p12"] is JsonObject placed && Designer.Workspace is { } root
            && Path.Combine((string?)placed["folder"] ?? "", board, "layout", board + ".clay") is var clay && File.Exists(Path.Combine(root, clay)))
            views["rvPcb"] = new JsonObject { ["file"] = clay.Replace('\\', '/') };

        if (state?["review"] is not JsonObject made)
        {
            ro["review"] = Designer.Table([""], [""], []);
            ro["loadTable"] = Designer.Table([""], [""], []);
            ro["gateTable"] = Designer.Table([""], [""], []);
            ro["reviewInfo"] = inp.OnePath ? "The load and the stability of the design, as the report will have them." : "The loads, the combiner's phase and the stability of the design, as the report will have them.";
            steps["review"] = "notStarted";
            return;
        }
        bool same = Bench(inp, h, p4, q, id, state) is { } bench && CircuitStep.DesignOf(bench.Cnl) == (string?)made["design"];
        double[] fs = Doubles(made["f"]);
        JsonObject[] states = [.. made["states"]!.AsArray().Select(s => s!.AsObject())];
        double full = (double)states[1]["dbm"]!;
        ro["reviewInfo"] = same ? $"At {Designer.Fq(fs[1])}, dies at {(string?)made["dies"] ?? $"{F((double)made["dieC"]!, "0")} °C"}; full power is {F(full, "0.0")} dBm." : "The design has changed. Simulate again.";

        var rows = new JsonArray();
        void Row(string what, string value, string? grade, string goal) => rows.Add(new JsonArray(what, same && grade is not null ? Designer.Judged(value, grade) : value, goal));
        if (made["phase"] is JsonObject phase)
        {
            double[] turns = Doubles(phase["turns"]), at = Doubles(phase["at"]), over = Doubles(phase["over"]);
            Row("Combiner", $"{F(turns[0], "0")}/{F(turns[1], "0")}", null, "—");
            foreach (var (k, name) in new[] { (0, "Main phase to node"), (1, "Peaking phase to node") })
                Row(name, $"{Deg(at[k])}, {F(Math.Abs(over[k]), "0")}° {(over[k] > 0 ? "long" : "short")}", Designer.Grade(Math.Max(0, Math.Abs(over[k]) - 15), 10, 30), Deg(-turns[k]));
        }
        Complex Load(int k, int n) => Pair(states[k]["loads"]![n]![1]);
        static string Z(Complex z) => $"{F(z.Real, "0.0")}{(z.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(z.Imaginary), "0.0")} Ω".Replace('-', '−');
        int finals = Loadlines.Reads(inp.OnePath, false).Length;
        (int K, string Name)[] each = [.. Loadlines.Reads(inp.OnePath, states.Length > finals).Select((q, k) => (k, q.Name))];
        foreach (var (k, name) in each)
            Row(name + ", f0 load", Z(Load(k, 0)), Designer.Grade(Math.Max(0, Math.Abs(Phasing.Degrees(Load(k, 0))) - 25), 20, 90), "real");
        foreach (var (k, name) in each[1..finals])
            Row(name + ", 2f0 load", Z(Load(k, 1)), Designer.Grade(Math.Max(0, Load(k, 1).Real / Load(k, 1).Magnitude - 0.25), 0.25, 1), "reactive");
        GateSource[] gates = [.. (made["gates"] as JsonArray ?? []).Select(g => new GateSource((string)g!["name"]!, Doubles(g["f"]), [.. Doubles(g["r"]).Zip(Doubles(g["x"]), (r, x) => new Complex(r, x))]))];
        for (int k = 0; k < gates.Length; k++)
        {
            Row($"{gates[k].Name} gate source, 2f0", Z(gates[k].At(2 * fs[1])), null, "—");
            if ((bool)made["gates"]![k]!["on"]!) Row($"{gates[k].Name} gate, 2nd harmonic short at", gates[k].Lowest(fs[1]) is { } dip ? $"{Designer.Fq(dip)}, {F(dip / (2 * fs[1]), "0.00")} × 2f0" : "none", null, "near 2f0");
        }
        ro["gateTable"] = Designer.Table(["Source, Ω", "", .. fs.Select(f => Designer.Fq(f))], ["", "", "", "", ""],
            [.. gates.SelectMany(g => new[] { 1, 2 }.Select(n => (string[])[n == 1 ? g.Name : "", n == 1 ? "f0" : "2f0", .. fs.Select(f => Z(g.At(n * f)).Replace(" Ω", ""))]))]);
        JsonObject[] Runs(string name) => [.. (made[name] as JsonArray ?? []).Select(p => p!.AsObject())];
        var (paths, whole) = (Runs("paths"), Runs("whole"));
        if ((inp.OnePath ? whole : paths) is { Length: > 0 } judged)      // with one path the whole amplifier is it
        {
            double needs = judged.Max(p => (double?)p["loss"] ?? double.PositiveInfinity);
            bool? steady = whole.Length > 0 ? whole.All(w => (double)w["least"]! >= 1) : null;
            var figure = ReportStep.PathFigure(true, needs, steady, inp.PathLoss);
            Row(inp.OnePath ? "Stability" : "Each path's stability", needs == 0 ? "μ, μ′ ≥ 1" : double.IsFinite(needs) ? $"needs {F(needs, "0.0")} dB input loss" : "no input loss is enough",
                !inp.PathStable ? null : (bool?)figure["met"] == true ? "good" : (bool?)figure["near"] == true ? "fair" : "bad", !inp.PathStable ? "not required" : inp.PathLoss > 0 ? $"at most {F(inp.PathLoss, "0.#")} dB" : "required");
        }
        foreach (var (w, name) in whole.Zip(inp.BiasStates.Select(b => inp.OnePath ? $"Stability, {b.Short}" : $"Full Doherty, peaking class {b.Short}")))
            Row(name, $"μ, μ′ ≥ {F(Math.Floor(100 * (double)w["least"]!) / 100, "0.00")}", (double)w["least"]! >= 1 ? "good" : "bad", "≥ 1");
        JsonObject[] zs = Runs("baseband");
        if (zs.Length > 1)
            foreach (var (k, name) in inp.Paths.Select((q, k) => (k, q.Path.Label + " drain")))
                Row(name + ", baseband peak", Doubles(zs[k]["first"]) is [var f, var ohms] ? $"{F(f / 1e6, "0")} MHz, {F(ohms, ohms < 10 ? "0.0" : "0")} Ω" : "none to 1 GHz", null, "—");
        ro["loadTable"] = Designer.Table(["Load, Ω", "", .. fs.Select(f => Designer.Fq(f))], ["", "", "", "", ""],
            [.. each.SelectMany(q => Enumerable.Range(0, 3).Select(n => (string[])[n == 0 ? q.Name : "", n == 0 ? "f0" : $"{n + 1}f0", .. Enumerable.Range(0, 3).Select(f => Z(Pair(states[q.K]["loads"]![n]![f])).Replace(" Ω", ""))]))]);
        ro["review"] = new JsonObject { ["columns"] = Designer.Strings(["", "Simulated", "Goal"]), ["units"] = Designer.Strings(["", "", ""]), ["rows"] = rows };
        steps["review"] = same ? Designer.Worst(rows) : "attention";
        if (!same) return;

        // ── the loads: one reference for the final stage's three charts, as in the report ──
        double[] refs = [.. new[] { states.Take(finals), states.Skip(finals) }.Where(q => q.Any()).Select(q => Reference([.. q.Select(s => s["loads"]!.AsArray().Select(l => l!.AsArray().Select(Pair).ToArray()).ToArray())]))];     // the driver's loads are far from the final's
        (string Name, string Glyph, string Color)[] harmonics = [("f0", "circle", "blue"), ("2f0", "triangle", "red"), ("3f0", "square", "green")];
        foreach (var (k, name) in each)
        {
            double z0 = refs[k < finals ? 0 : 1];
            var d = new PlotData(payload).Axis("freq", "Hz", fs);
            var traces = new JsonArray();
            for (int n = 0; n < 3; n++)
            {
                d.Cx("H" + (n + 1), ["freq"], [.. states[k]["loads"]![n]!.AsArray().Select(z => (Pair(z) - z0) / (Pair(z) + z0))]);
                traces.Add(new JsonObject { ["cube"] = "H" + (n + 1), ["label"] = harmonics[n].Name, ["color"] = "black", ["width"] = 1, ["glyph"] = harmonics[n].Glyph, ["glyphsize"] = 4, ["glyphcolor"] = harmonics[n].Color });
            }
            views[k >= finals ? $"rvLoad{3 + k - finals}" : $"rvLoad{(inp.OnePath ? "One" : "")}{k}"] = d.View(new JsonObject { ["title"] = $"{name}; {F(z0, "0")} Ω chart", ["x"] = new JsonObject { ["label"] = " " }, ["traces"] = traces });
        }

        // ── what each gate looks back into: one reference for both, the sweep between the harmonics as a thin line ──
        double zg = gates.Length == 0 ? 1 : GateReference(gates.SelectMany(g => fs.Select(g.At)));
        for (int k = 0; k < gates.Length; k++)
        {
            Complex[] Gamma(IEnumerable<Complex> z) => [.. z.Select(v => (v - zg) / (v + zg))];
            var (fa, za) = gates[k].Between(fs[0], 2 * fs[^1]);
            var d = new PlotData(payload).Axis("all", "Hz", fa).Cx("Sweep", ["all"], Gamma(za));
            var traces = new JsonArray(new JsonObject { ["cube"] = "Sweep", ["label"] = "f0 to 2f0", ["color"] = "gray", ["width"] = 0.8 });
            for (int n = 1; n < 3; n++)
            {
                double[] at = [.. fs.Select(f => n * f)];
                d.Axis("f" + n, "Hz", at).Cx("H" + n, ["f" + n], Gamma(at.Select(gates[k].At)));
                traces.Add(new JsonObject { ["cube"] = "H" + n, ["label"] = harmonics[n - 1].Name, ["color"] = "black", ["width"] = 1, ["glyph"] = harmonics[n - 1].Glyph, ["glyphsize"] = 4, ["glyphcolor"] = harmonics[n - 1].Color });
            }
            views[(inp.OnePath ? "rvGateOne" : "rvGate") + k] = d.View(new JsonObject { ["title"] = $"{gates[k].Name} gate source; {F(zg, "0")} Ω", ["x"] = new JsonObject { ["label"] = " " }, ["traces"] = traces });
        }

        if (made["phase"] is JsonObject ph)
            views["rvPhase"] = new PlotData(payload).Axis("freq", "Hz", Doubles(ph["fs"])).Real("Main", ["freq"], Doubles(ph["main"]), "°").Real("Peaking", ["freq"], Doubles(ph["peak"]), "°").View(new JsonObject
            {
                ["title"] = $"{(string?)ph["name"]}: S21 phase, intrinsic drain to combining node", ["x"] = new JsonObject { ["label"] = "Frequency" }, ["freqUnit"] = Designer.FrequencyUnit, ["y"] = new JsonObject { ["label"] = "Phase (°)" },
                ["traces"] = new JsonArray(Line("Main", "Main", "blue"), Line("Peaking", "Peaking", "red")),
                ["markers"] = new JsonArray(new JsonObject { ["trace"] = "Main", ["x"] = fs[1] }, new JsonObject { ["trace"] = "Peaking", ["x"] = fs[1] }),
            });

        string[] colors = inp.OnePath ? ["red", "blue", "green"] : ["blue", "green", "red"];
        foreach (var (name, title, runs) in new[] { ("rvPaths", "Each path on the board", paths), inp.OnePath ? ("rvWholeOne", "Stability on the board", whole) : ("rvWhole", "Full Doherty", whole) })
        {
            if (runs.Length == 0) continue;
            var d = new PlotData(payload);
            var traces = new JsonArray();
            for (int i = 0; i < runs.Length; i++)
            {
                string label = (string)runs[i]["name"]!;
                d.Axis("f" + i, "Hz", Doubles(runs[i]["f"])).Real("L" + i, ["f" + i], Doubles(runs[i]["load"])).Real("S" + i, ["f" + i], Doubles(runs[i]["source"]));
                traces.Add(Line("L" + i, "μ, " + label, colors[i]));
                var source = Line("S" + i, "μ′, " + label, colors[i]);
                source["line"] = "dashed";
                traces.Add(source);
            }
            views[name] = d.View(new JsonObject
            {
                ["title"] = title, ["x"] = new JsonObject { ["label"] = "Frequency" }, ["freqUnit"] = Designer.FrequencyUnit, ["y"] = new JsonObject { ["label"] = "μ, μ′", ["min"] = name == "rvPaths" ? -1 : 0, ["max"] = name == "rvPaths" ? 2 : 3, ["step"] = 0.5 },
                ["traces"] = traces, ["lines"] = new JsonArray(new JsonObject { ["y"] = 1.0, ["side"] = "below" }),
            });
        }

        if (zs.Length > 0)
        {
            var d = new PlotData(payload).Axis("freq", "Hz", Doubles(zs[0]["f"]));
            var traces = new JsonArray();
            foreach (var (z, (label, color)) in zs.Zip(inp.OnePath ? [("Final drain", "blue"), ("Final gate", "green")] : new[] { ("Main drain", "blue"), ("Peaking drain", "red"), ("Main gate", "green"), ("Peaking gate", "orange") }))
            {
                d.Real("Z" + traces.Count, ["freq"], Doubles(z["ohms"]), "Ω");
                traces.Add(Line("Z" + traces.Count, label, color));
            }
            views["rvBase"] = d.View(new JsonObject
            {
                ["title"] = "Baseband impedance at the dies, transistors out", ["x"] = new JsonObject { ["label"] = "Frequency", ["min"] = 0, ["max"] = 1e9 }, ["freqUnit"] = "MHz", ["y"] = new JsonObject { ["label"] = "|Z| (Ω)" }, ["traces"] = traces,
            });
        }
        Lines(made, states, views, payload);
        if (states.Length > finals) views["rvDriver"] = DriverLines(made, states, finals, payload);

        static string Deg(double a) => $"{F(a, "0")}°".Replace('-', '−');
        static JsonObject Line(string cube, string label, string color) => new() { ["cube"] = cube, ["label"] = label, ["color"] = color };
    }

    /// <summary>The simulated loadlines on their IV curves, on the load lines the design is made to.</summary>
    private static void Lines(JsonObject made, JsonObject[] states, JsonObject views, List<double> payload)
    {
        JsonObject Slot(double[] a) { var o = new JsonObject { ["at"] = payload.Count, ["count"] = a.Length }; payload.AddRange(a); return o; }
        foreach (var (view, iv, on) in new[] { ("loadLine", 0, new[] { (0, "simulated, average power", "orange"), (1, "simulated, full power", "red") }), ("loadMain", 0, new[] { (0, "simulated, peaking off", "orange"), (1, "simulated, full power", "red") }), ("loadPeak", 1, new[] { (2, "simulated, full power", "red") }) })
        {
            if (views[view] is not JsonObject v || v["data"] is not JsonObject data || v["plot"] is not JsonObject plot || plot["traces"] is not JsonArray traces) continue;
            void Add(string name, double[] x, double[] y, string label, string color, double width)
            {
                data["axes"]!.AsObject()["v" + name] = new JsonObject { ["unit"] = "V", ["values"] = Slot(x) };
                data["cubes"]!.AsObject()[name] = new JsonObject { ["axes"] = Designer.Strings(["v" + name]), ["kind"] = "real", ["values"] = Slot(y), ["unit"] = "A" };
                traces.Add(new JsonObject { ["cube"] = name, ["label"] = label, ["color"] = color, ["width"] = width });
            }
            var family = made["iv"]![iv]!;
            double[] grid = Doubles(family["v"]);
            double[][] curves = [.. family["a"]!.AsArray().Select(Doubles)];
            // the ideal lines at fixed drives make way for them
            foreach (var t in traces.Where(t => ((string?)t!["label"])?.StartsWith('×') == true).ToArray()) traces.Remove(t);
            if (traces.FirstOrDefault(t => (string?)t!["label"] == "at Drive") is JsonObject ideal) (ideal["label"], ideal["color"]) = ("ideal, at Drive", "blue");
            // one trace for them all, there and back: they meet at 0 V, where none conducts, and past the plot's right edge
            double[] beyond = [.. grid, 2 * grid[^1]];
            if (plot["x"] is JsonObject volts) (volts["min"], volts["max"]) = (0, grid[^1]);
            Add("IV", [.. curves.SelectMany((_, n) => n % 2 == 0 ? beyond : beyond.Reverse())], [.. curves.SelectMany((c, n) => c.Append(c[^1]).ToArray() is var a && n % 2 == 0 ? a : a.Reverse())], $"IV, Vgs {F((double)family["low"]!, "0.0")} to {F((double)family["high"]!, "0.0")} V", "gray", 0.8);
            double most = 0;
            foreach (var (k, label, color) in on)
            {
                double[] x = Doubles(states[k]["v"]), y = Doubles(states[k]["a"]);
                Add("Sim" + k, [.. x, x[0]], [.. y, y[0]], label, color, 2);
                most = Math.Max(most, y.Max());
            }
            if (plot["y"] is JsonObject axis && (double?)axis["max"] is { } top && 1.1 * most > top) axis["max"] = 1.1 * most;
        }
    }

    /// <summary>The driver's loadlines while the final stage is backed off and at full power, on the driver's curves.</summary>
    private static JsonObject DriverLines(JsonObject made, JsonObject[] states, int finals, List<double> payload)
    {
        var family = made["iv"]![finals - 1]!;
        double[] grid = Doubles(family["v"]), beyond = [.. grid, 2 * grid[^1]];
        double[][] curves = [.. family["a"]!.AsArray().Select(Doubles)];
        var d = new PlotData(payload).Axis("vIV", "V", [.. curves.SelectMany((_, n) => n % 2 == 0 ? beyond : beyond.Reverse())])
            .Real("IV", ["vIV"], [.. curves.SelectMany((c, n) => c.Append(c[^1]).ToArray() is var a && n % 2 == 0 ? a : a.Reverse())], "A");
        var traces = new JsonArray(new JsonObject { ["cube"] = "IV", ["label"] = $"IV, Vgs {F((double)family["low"]!, "0.0")} to {F((double)family["high"]!, "0.0")} V", ["color"] = "gray", ["width"] = 0.8 });
        double top = 0;
        foreach (var (k, label, color) in new[] { (finals, "final backed off", "orange"), (finals + 1, "final at full power", "red") })
        {
            double[] x = Doubles(states[k]["v"]), y = Doubles(states[k]["a"]);
            d.Axis("v" + k, "V", [.. x, x[0]]).Real("Sim" + k, ["v" + k], [.. y, y[0]], "A");
            top = Math.Max(top, Loadlines.Ceiling(x, y, grid, curves));
            traces.Add(new JsonObject { ["cube"] = "Sim" + k, ["label"] = $"{label}, {F((double)states[k]["dbm"]!, "0.0")} dBm", ["color"] = color, ["width"] = 2 });
        }
        return d.View(new JsonObject
        {
            ["title"] = "Driver loadlines", ["x"] = new JsonObject { ["label"] = "Vds (V)", ["min"] = 0, ["max"] = grid[^1] }, ["y"] = new JsonObject { ["label"] = "Id (A)", ["min"] = 0, ["max"] = 1.05 * top }, ["traces"] = traces,
        });
    }

    /// <summary>The chart reference, Ω, that keeps every load nearest the circle while the fundamental ones are not crowded at its left edge.</summary>
    internal static double Reference(Complex[][][] loads)
    {
        double Reach(double z, int from, int to) => loads.Max(q => q[from..to].Max(h => h.Max(v => ((v - z) / (v + z)).Magnitude)));
        double[] all = [5, 10, 20, 50, 100], fit = [.. all.Where(z => Reach(z, 0, 1) < 0.85)];
        return fit.Length > 0 ? fit.MinBy(z => Reach(z, 0, 3)) : all.MinBy(z => Reach(z, 0, 1));
    }
}
