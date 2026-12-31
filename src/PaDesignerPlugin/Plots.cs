// The plots of §4.1 that phases 1 and 2 can draw, as plugin plot views. Every value comes from the library's grid; this
// file only lays the numbers out as named axes and cubes. Numbers go in the binary payload, which also carries NaN for a
// point a curve does not reach (JSON cannot).
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal sealed class PlotData(List<double> payload)
{
    private readonly JsonObject _axes = new(), _cubes = new();

    private JsonObject Slot(IReadOnlyCollection<double> a)
    {
        var o = new JsonObject { ["at"] = payload.Count, ["count"] = a.Count };
        payload.AddRange(a);
        return o;
    }

    public PlotData Axis(string name, string unit, double[] v) { _axes[name] = new JsonObject { ["unit"] = unit, ["values"] = Slot(v) }; return this; }

    public PlotData Real(string name, string[] axes, double[] v, string unit = "")
    {
        _cubes[name] = new JsonObject { ["axes"] = Designer.Strings(axes), ["kind"] = "real", ["values"] = Slot(v), ["unit"] = unit };
        return this;
    }

    public PlotData Cx(string name, string[] axes, Complex[] z)
    {
        _cubes[name] = new JsonObject
        {
            ["axes"] = Designer.Strings(axes), ["kind"] = "complex",
            ["re"] = Slot([.. z.Select(c => c.Real)]), ["im"] = Slot([.. z.Select(c => c.Imaginary)]),
        };
        return this;
    }

    public JsonObject View(JsonObject plot)
    {
        if (!plot.ContainsKey("legend")) plot["legend"] = "Inside";
        return new() { ["data"] = new JsonObject { ["axes"] = _axes, ["cubes"] = _cubes }, ["plot"] = plot };
    }
}

internal static class Plots
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);

    private static JsonObject Trace(string cube, string? label = null, bool right = false, string? y = null)
    {
        var t = new JsonObject { ["cube"] = cube };
        if (label is not null) t["label"] = label;
        if (right) t["axis"] = "right";
        if (y is not null) t["y"] = y;
        return t;
    }

    private static JsonObject Label(string label) => new() { ["label"] = label };

    /// <summary>The peak power's axis: whole dBm, at least 6 dB of them, so a narrow band's few tenths do not fill it.</summary>
    private static JsonObject PeakAxis(ArchitectureResult a)
    {
        var p = a.AtOutputPower.Select(v => 10 * Math.Log10(v.PeakPower * 1000)).Where(double.IsFinite).ToArray();
        if (p.Length == 0) return Label("Peak (dBm)");
        double top = Math.Ceiling(p.Max() + 1), low = Math.Min(Math.Floor(p.Min()), top - 6);
        return new() { ["label"] = "Peak (dBm)", ["min"] = low, ["max"] = top };
    }

    /// <summary>Grid indices nearest to <paramref name="count"/> evenly spaced frequencies across the bands.</summary>
    internal static int[] DisplayIndices(Heavy h, int count = 9)
    {
        var g = h.Arch.Grid;
        double lo = g.Frequencies[0], hi = g.Frequencies[^1];
        var o = new List<int>();
        foreach (double f in Evaluator.Linspace(lo, hi, count))
        {
            int best = 0;
            for (int fi = 1; fi < g.Nf; fi++) if (Math.Abs(g.Frequencies[fi] - f) < Math.Abs(g.Frequencies[best] - f)) best = fi;
            if (!o.Contains(best)) o.Add(best);
        }
        return [.. o];
    }

    private static JsonObject Styled(JsonObject trace, double width, double opacity)
    {
        trace["width"] = width;
        if (opacity < 1) trace["opacity"] = opacity;
        return trace;
    }

    /// <summary>A device limit behind the load lines: thin, dashed, faded gray.</summary>
    private static JsonObject Limit(JsonObject trace)
    {
        (trace["color"], trace["line"]) = ("gray", "dashed");
        return Styled(trace, 1, 0.5);
    }

    public static JsonObject Views(Inputs inp, Heavy h, List<double> payload)
    {
        var a = h.Arch;
        var prob = a.Problem;
        double f = inp.F, x = Math.Clamp(inp.Drive, 0.02, 1);
        var views = new JsonObject();
        string at = Designer.Fq(f);

        // ── load lines: Id against Vd at the generator at fixed drives, and at the slider's — always as many, so the legend stays as it is ──
        double[] levels = [0.2, 0.4, 0.6, 0.8, 1.0, x];
        var gl = Evaluator.Solve(prob, [f], levels);
        for (int k = 0; k < inp.Paths.Count; k++)
        {
            var d = new PlotData(payload);
            var dev = (IdealDevice)prob.Devices[k];
            var law = prob.Drives[k];
            double ipk = dev.PeakCurrent * law.PeakOverFundamental;
            var traces = new JsonArray();
            int n = 73;
            for (int j = 0; j < levels.Length; j++)
            {
                int i = gl.Index(0, j) * gl.Nd + k;
                var c = gl.Current[i];
                var v = gl.Voltage[i];
                double cc = law.Law == ConductionLaw.ClassC && levels[j] > law.TurnOn ? law.TurnOn / levels[j] : 0;
                double scale = cc > 0 ? c.Magnitude / DriveLaw.Fundamental(1, cc) : 2 * c.Magnitude;
                var vd = new double[n];
                var id = new double[n];
                for (int t = 0; t < n; t++)
                {
                    double wt = 2 * Math.PI * t / (n - 1);
                    vd[t] = dev.Vdd - (v * Complex.FromPolarCoordinates(1, wt)).Real;
                    id[t] = scale * Math.Max(0, Math.Cos(wt + c.Phase) - cc);
                }
                d.Axis($"v{j}", "V", vd).Real($"L{j}", [$"v{j}"], id, "A");
                traces.Add(j == levels.Length - 1 ? Styled(Trace($"L{j}", "at Drive"), 2, 1) : Styled(Trace($"L{j}", $"× {F(levels[j], "0.0")}"), 1, 0.4));
            }
            d.Axis("vmax", "V", [0, 2 * dev.Vdd]).Real("Imax", ["vmax"], [ipk, ipk], "A");
            d.Axis("vk", "V", [dev.Vdd - dev.SwingLimit, dev.Vdd - dev.SwingLimit]).Real("Knee", ["vk"], [0, ipk], "A");
            traces.Add(Limit(Trace("Imax", "peak current")));
            traces.Add(Limit(Trace("Knee", "knee")));
            views[inp.OnePath ? "loadLine" : k == 0 ? "loadMain" : "loadPeak"] = d.View(new JsonObject
            {
                ["title"] = $"{Designer.Cap(dev.Name)} at {at}", ["x"] = Label("Vd (V)"), ["y"] = new JsonObject { ["label"] = "Id (A)", ["min"] = 0, ["max"] = ipk * 1.1 },
                ["traces"] = traces,
            });
        }

        // ── V and I against drive ──
        {
            var gv = Evaluator.Solve(prob, [f], Architecture.Drives);
            var d = new PlotData(payload).Axis("drive", "", Architecture.Drives);
            string[] names = inp.OnePath ? ["Final"] : ["Main", "Peak"];
            var traces = new JsonArray();
            for (int k = 0; k < inp.Paths.Count; k++)
            {
                var dev = prob.Devices[k];
                var sw = new double[gv.Nx]; var cu = new double[gv.Nx]; var dc = new double[gv.Nx];
                for (int xi = 0; xi < gv.Nx; xi++)
                {
                    sw[xi] = gv.SwingRatio(0, xi, k);
                    cu[xi] = gv.CurrentRatio(0, xi, k);
                    dc[xi] = gv.DevicePdc[gv.Index(0, xi) * gv.Nd + k] / dev.Vdd / dev.PeakCurrent;
                }
                d.Real($"V{names[k]}", ["drive"], sw).Real($"I{names[k]}", ["drive"], cu).Real($"Dc{names[k]}", ["drive"], dc);
                traces.Add(Trace($"V{names[k]}", $"{Designer.Cap(dev.Name)} V")); traces.Add(Trace($"I{names[k]}", $"{Designer.Cap(dev.Name)} I1")); traces.Add(Trace($"Dc{names[k]}", $"{Designer.Cap(dev.Name)} Idc"));
            }
            views["vi"] = d.View(new JsonObject
            {
                ["title"] = $"V and I at {at}", ["x"] = Label("Drive"), ["y"] = new JsonObject { ["label"] = "V/Vmax, I/Imax", ["min"] = 0, ["max"] = 1.2 },
                ["traces"] = traces, ["lines"] = new JsonArray(new JsonObject { ["y"] = 1.0, ["side"] = "above" }),
                ["cursors"] = new JsonArray(new JsonObject { ["bind"] = "drive", ["label"] = "drive" }),
            });
        }

        var g = a.Grid;
        var f5 = DisplayIndices(h, 5);
        double[] f5v = [.. f5.Select(i => g.Frequencies[i])];
        // the frequency slider's own curve, drawn over the band's faded ones
        var gAt = Evaluator.Solve(prob, [f], g.Drives);

        // ── load modulation on a Smith chart, each device normalized to its own Ropt, one locus per frequency ──
        if (!inp.OnePath)
        {
            var d = new PlotData(payload).Axis("f", "Hz", f5v);
            double bb = prob.Drives[1].Law == ConductionLaw.ClassB ? 0 : prob.Drives[1].TurnOn;
            var xsP = Enumerable.Range(0, g.Nx).Where(xi => g.Drives[xi] > bb + 0.02).ToArray();
            for (int k = 0; k < inp.Paths.Count; k++)
            {
                var dev = prob.Devices[k];
                double ropt = dev.SwingLimit / dev.PeakCurrent;
                var xs = k == 0 ? Enumerable.Range(0, g.Nx).ToArray() : xsP;
                d.Axis(k == 0 ? "xm" : "xp", "", [.. xs.Select(xi => g.Drives[xi])]);
                var z = new Complex[f5.Length * xs.Length];
                for (int a5 = 0; a5 < f5.Length; a5++)
                    for (int j = 0; j < xs.Length; j++)
                    {
                        var zl = g.LoadAt(f5[a5], xs[j], k) / ropt;
                        z[a5 * xs.Length + j] = (zl - 1) / (zl + 1);
                    }
                d.Cx(inp.Paths[k].Path.Label, ["f", k == 0 ? "xm" : "xp"], z);
                d.Cx(k == 0 ? "MainAt" : "PeakingAt", [k == 0 ? "xm" : "xp"], [.. xs.Select(xi => { var zl = gAt.LoadAt(0, xi, k) / ropt; return (zl - 1) / (zl + 1); })]);
            }
            views["lm"] = d.View(new JsonObject
            {
                ["title"] = $"Load over drive at {at}, ÷ own Ropt; faded: over the band",
                ["traces"] = new JsonArray(Styled(Trace("MainAt", "Main"), 2, 1), Styled(Trace("PeakingAt", "Peaking"), 2, 1),
                                           Styled(Trace("Main", "Main, band"), 1, 0.3), Styled(Trace("Peaking", "Peaking, band"), 1, 0.3)),
            });
        }

        // ── efficiency against output power, with the signal's power distribution behind it ──
        double pkDbm = 10 * Math.Log10(inp.PeakPower * 1000);
        var pout = Enumerable.Range(0, 97).Select(i => Math.Floor(pkDbm) - 22 + 0.25 * i).ToArray();
        {
            var d = new PlotData(payload).Axis("f", "Hz", f5v).Axis("pout", "dBm", pout);
            (double[] Eff, double[] Gain, double[] Phase) OverPout(Grid from, int[] at)
            {
                var (eff, gain, phase) = (new double[at.Length * pout.Length], new double[at.Length * pout.Length], new double[at.Length * pout.Length]);
                for (int i = 0; i < at.Length; i++)
                {
                    var (pw, ef, gn, ph) = Curves(from, at[i]);
                    for (int j = 0; j < pout.Length; j++)
                    {
                        double p = Math.Pow(10, pout[j] / 10) / 1000;
                        bool inside = pw.Length > 0 && p >= pw[0] && p <= pw[^1];
                        eff[i * pout.Length + j] = inside ? 100 * Interp(p, pw, ef) : double.NaN;
                        gain[i * pout.Length + j] = inside ? Interp(p, pw, gn) : double.NaN;
                        phase[i * pout.Length + j] = inside ? Interp(p, pw, ph) : double.NaN;
                    }
                }
                return (eff, gain, phase);
            }
            var (eff, gain, phase) = OverPout(g, f5);
            var (effAt, gainAt, phaseAt) = OverPout(gAt, [0]);
            var sig = inp.Distribution;
            // The signal's power distribution per dB: its cumulative weight differenced across each bin, so the bins in dB
            // stay smooth however the distribution is sampled.
            var order = Enumerable.Range(0, sig.Ratio.Length).OrderBy(i => sig.Ratio[i]).ToArray();
            var rs = order.Select(i => sig.Ratio[i]).ToArray();
            var cum = new double[rs.Length];
            for (int i = 0, k = 0; i < order.Length; i++) cum[i] = (k++ == 0 ? 0 : cum[i - 1]) + sig.Weight[order[i]];
            double Cdf(double r) => r < rs[0] ? 0 : Interp(r, rs, cum);
            var pdf = new double[pout.Length];
            for (int j = 0; j < pout.Length; j++)
            {
                double r0 = Math.Pow(10, (pout[j] - 0.125) / 10) / 1000 / inp.AveragePower, r1 = Math.Pow(10, (pout[j] + 0.125) / 10) / 1000 / inp.AveragePower;
                pdf[j] = 100 * (Cdf(r1) - Cdf(r0)) / 0.25;
            }
            d.Real("Eff", ["f", "pout"], eff).Real("EffAt", ["pout"], effAt).Real("Signal", ["pout"], pdf);
            var shown = new JsonArray(Styled(Trace("EffAt", $"η at {at}"), 2, 1), Styled(Trace("Eff", "η, band"), 1, 0.3));
            if (h.Beside is { } two)
            {
                double avg = 10 * Math.Log10(inp.AveragePower * 1000);
                d.Real("Two", ["pout"], OverPout(two, [0]).Eff).Axis("avg", "dBm", [avg, avg]).Real("Average", ["avg"], [0, 90]);
                shown.Add(Styled(Trace("Two", "ideal Doherty"), 2, 0.6)); shown.Add(Limit(Trace("Average", "average")));
            }
            shown.Add(Trace("Signal", "signal", right: true));
            views["effPout"] = d.View(new JsonObject
            {
                ["title"] = $"At {at}; signal {(inp.SignalPapr > 0 ? F(inp.SignalPapr, "0.#") + " dB PAPR" : "CW")} at {F(inp.AveragePower, "0.#")} W",
                ["x"] = Label("Pout (dBm)"), ["y"] = new JsonObject { ["label"] = "η (%)", ["min"] = 0, ["max"] = 90 }, ["y2"] = new JsonObject { ["label"] = "Signal (% per dB)", ["min"] = 0, ["max"] = 15 },
                ["traces"] = shown,
            });

            var dm = new PlotData(payload).Axis("f", "Hz", f5v).Axis("pout", "dBm", pout).Real("Gain", ["f", "pout"], gain).Real("Phase", ["f", "pout"], phase)
                .Real("GainAt", ["pout"], gainAt).Real("PhaseAt", ["pout"], phaseAt);
            views["am"] = dm.View(new JsonObject
            {
                ["title"] = $"AM-AM, AM-PM at {at}; faded: over the band", ["x"] = Label("Pout (dBm)"), ["y"] = Label("Gain (dB)"), ["y2"] = Label("Phase (°)"),
                ["traces"] = new JsonArray(Styled(Trace("GainAt", "gain"), 2, 1), Styled(Trace("PhaseAt", "phase", right: true), 2, 1),
                                           Styled(Trace("Gain", "gain, band"), 1, 0.3), Styled(Trace("Phase", "phase, band", right: true), 1, 0.3)),
            });
        }

        // ── efficiency against frequency, in the chosen §9.2 view, peak power beside it ──
        {
            bool actual = inp.View92 != "at output power";
            var v = actual ? a.AtActualPeak : a.AtOutputPower;
            var d = new PlotData(payload).Axis("freq", "Hz", g.Frequencies)
                .Real("EffBo", ["freq"], [.. v.Select(p => 100 * p.Efficiency)])
                .Real("EffAvg", ["freq"], [.. v.Select(p => 100 * p.AverageEfficiency)])
                .Real("Peak", ["freq"], [.. a.AtOutputPower.Select(p => 10 * Math.Log10(p.PeakPower * 1000))]);
            var traces = new JsonArray(Trace("EffBo", $"η@{F(inp.OboDb, "0.#")} dB"), Trace("EffAvg", "average η"), Trace("Peak", "peak (dBm)", right: true));
            if (inp.Compare)
                foreach (var (name, r, _) in Designer.Entries(inp, h).Skip(1))
                {
                    string cube = "C" + traces.Count;
                    var cv = actual ? r.AtActualPeak : r.AtOutputPower;
                    if (cv.Length != g.Nf) continue;
                    d.Real(cube, ["freq"], [.. cv.Select(p => 100 * p.AverageEfficiency)]);
                    traces.Add(Trace(cube, name));
                }
            var markers = new JsonArray();
            // One marker per band, at its point shortest of peak power.
            foreach (var b in inp.BandRanges)
                if (a.AtOutputPower.Where(p => p.LacksHeadroom && p.Frequency >= b.Low - 1 && p.Frequency <= b.High + 1)
                        .OrderBy(p => p.HeadroomDb).FirstOrDefault() is { } worst)
                    markers.Add(new JsonObject { ["trace"] = "EffAvg", ["x"] = worst.Frequency });
            var lines = new JsonArray([.. inp.BandRanges.Select(b => (JsonNode)new JsonObject { ["y"] = inp.Floor, ["side"] = "below", ["xStart"] = b.Low, ["xEnd"] = b.High })]);
            views["effF"] = d.View(new JsonObject
            {
                ["title"] = (actual ? $"{F(inp.OboDb, "0.#")} dB below the actual peak" : $"At {F(inp.AveragePower, "0.#")} W average") + "; marked: lacks headroom",
                ["x"] = Label("Frequency"), ["freqUnit"] = Designer.FrequencyUnit, ["y"] = new JsonObject { ["label"] = "η (%)", ["min"] = 0, ["max"] = 90 }, ["y2"] = PeakAxis(a),
                ["traces"] = traces, ["markers"] = markers, ["lines"] = lines,
                ["cursors"] = new JsonArray(new JsonObject { ["bind"] = "f", ["label"] = "f" }),
            });
        }

        // ── the combining node over the band against the load the design asks for there ──
        if (!inp.OnePath)
        {
            double rt = Math.Max(a.NodeTarget.Real, 1e-9);
            var term = (prob.Network as StarNetwork)?.Termination;
            var target = g.Frequencies.Select(fr => a.Problem.Network is StarNetwork sn && sn.LoadChain.Count == 0 && term is not null ? term.At(fr, sn.Centre) : a.NodeTarget).ToArray();
            var d = new PlotData(payload).Axis("freq", "Hz", g.Frequencies)
                .Cx("Node", ["freq"], [.. a.NodeLoad.Select(z => (z - rt) / (z + rt))])
                .Cx("Target", ["freq"], [.. target.Select(z => (z - rt) / (z + rt))]);
            views["node"] = d.View(new JsonObject
            {
                ["title"] = $"Node ÷ {F(rt, "0.00")} Ω", ["traces"] = new JsonArray(Trace("Node", "node"), Trace("Target", "target")),
                ["markers"] = new JsonArray(new JsonObject { ["trace"] = "Node", ["bind"] = "f" }),
            });
        }

        // ── band map: efficiency against frequency at each back-off from the specified peak, the peak power beside it ──
        {
            double[] bo = [0, 2, 4, 6, 8, 10, 12];
            var map = new double[bo.Length * g.Nf];
            for (int b = 0; b < bo.Length; b++)
                for (int fi = 0; fi < g.Nf; fi++)
                {
                    var (e, ok) = g.EfficiencyAtPower(fi, prob.SpecifiedPeak / Math.Pow(10, bo[b] / 10));
                    map[b * g.Nf + fi] = ok ? 100 * e : double.NaN;
                }
            var d = new PlotData(payload).Axis("backoff", "dB", bo).Axis("freq", "Hz", g.Frequencies).Real("Map", ["backoff", "freq"], map)
                .Real("Headroom", ["freq"], [.. a.AtOutputPower.Select(p => p.HeadroomDb)]);
            views["bandMap"] = d.View(new JsonObject
            {
                ["title"] = "η at each back-off from the specified peak", ["x"] = Label("Frequency"), ["freqUnit"] = Designer.FrequencyUnit,
                ["y"] = new JsonObject { ["label"] = "η (%)", ["min"] = 0, ["max"] = 90 }, ["y2"] = Label("Peak − spec (dB)"),
                ["traces"] = new JsonArray(Trace("Map", "back-off"), Trace("Headroom", "peak power", right: true)),
                ["cursors"] = new JsonArray(new JsonObject { ["bind"] = "f", ["label"] = "f" }),
            });
        }

        // ── trade-offs: bandwidth against efficiency at the back-off, each candidate a cross, the Pareto front a line ──
        {
            var e = Designer.Entries(inp, h);
            var pts = e.Select(x => (Bw: 100 * x.R.Contiguous.Fraction, Eff: 100 * x.R.InBands.WorstEfficiency)).ToList();
            var front = Architecture.Pareto([.. pts.Select(p => (p.Bw, p.Eff))]);
            var d = new PlotData(payload);
            var traces = new JsonArray();
            var fp = pts.Where((_, i) => front[i]).OrderBy(p => p.Bw).ToList();
            if (fp.Count > 0)
            {
                d.Axis("fbw", "", [.. fp.Select(p => p.Bw)]).Real("Front", ["fbw"], [.. fp.Select(p => p.Eff)]);
                traces.Add(Trace("Front", "Pareto front"));
            }
            double sx = Math.Max(0.4, 0.015 * Math.Max(1, pts.Max(p => p.Bw))), sy = 0.6;
            for (int i = 0; i < pts.Count; i++)
            {
                var (bw, ef) = pts[i];
                d.Axis($"c{i}", "", [bw - sx, bw + sx, bw, bw, bw]).Real($"P{i}", [$"c{i}"], [ef, ef, ef, ef - sy, ef + sy]);
                traces.Add(Trace($"P{i}", e[i].Name));
            }
            views["trade"] = d.View(new JsonObject
            {
                ["title"] = $"Worst η@{F(inp.OboDb, "0.#")} dB in band against bandwidth", ["x"] = Label("Bandwidth (%)"), ["y"] = Label("η (%)"),
                ["traces"] = traces,
            });
        }

        // ── Explain: the working behind every number ──
        {
            var rows = new JsonArray();
            var work = h.First is { } first ? Explain.Target(first, h.Process, h.Plan, h.Heat, h.Allowance, inp.SignalPapr).Concat(Explain.Architecture(a, inp.Context))
                : Explain.OnePath(inp.AveragePower, inp.PeakPower, h.Process, h.Plan, h.Class!, h.Heat[0], h.Allowance, inp.SignalPapr, a, inp.Context);
            if (h.Driver is { } dr) work = work.Append(Explain.Driver(dr, inp.AveragePower, inp.InterstageDb));
            foreach (var w in work) rows.Add(new JsonArray(w.Quantity, w.Value, w.Formula, w.Assumes, w.Level));
            views["explain"] = new JsonObject
            {
                ["columns"] = Designer.Strings(["Quantity", "Value", "Working", "Assumes", "Level"]), ["units"] = Designer.Strings(["", "", "", "", ""]), ["rows"] = rows,
            };
        }
        return views;
    }

    /// <summary>Along the drive at one frequency: output power made monotone, and efficiency, gain and phase beside it.</summary>
    private static (double[] P, double[] Eff, double[] Gain, double[] Phase) Curves(Grid g, int fi)
    {
        var p = new List<double>(); var e = new List<double>(); var gn = new List<double>(); var ph = new List<double>();
        double run = 0, ph0 = g.PhaseDeg(fi, 0), prev = ph0, unwrap = 0;
        for (int xi = 0; xi < g.Nx; xi++)
        {
            double po = g.Pout[g.Index(fi, xi)];
            double phi = g.PhaseDeg(fi, xi);
            while (phi + unwrap - prev > 180) unwrap -= 360;
            while (phi + unwrap - prev < -180) unwrap += 360;
            prev = phi + unwrap;
            if (po <= run * (1 + 1e-9)) continue;
            run = po;
            p.Add(po); e.Add(g.Efficiency(fi, xi)); gn.Add(g.GainDb(fi, xi)); ph.Add(prev - ph0);
        }
        return ([.. p], [.. e], [.. gn], [.. ph]);
    }

    private static double Interp(double x, double[] xs, double[] ys)
    {
        if (xs.Length == 0) return double.NaN;
        if (x <= xs[0]) return ys[0];
        if (x >= xs[^1]) return ys[^1];
        int j = Array.BinarySearch(xs, x);
        if (j >= 0) return ys[j];
        j = ~j;
        double w = (x - xs[j - 1]) / (xs[j] - xs[j - 1]);
        return ys[j - 1] + w * (ys[j] - ys[j - 1]);
    }
}
