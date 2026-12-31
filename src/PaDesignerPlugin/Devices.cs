// Phase 3 in the panel (DOH-5): the chain table read into the library's segments, the architecture's ideal devices
// replaced by level-1 ones, the odd mode and stability of the dies, and the Doherty-friendly report. Every number comes
// from CircuitRF.PaDesign; this file reads rows and arranges results.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

/// <summary>Everything phase 3 computes; cached with the rest of the heavy part.</summary>
internal sealed record Phase3(
    PaProblem? Problem, Grid? Grid, string? Refusal, double[] Widths, double[] GateSwing, double OffStateEfficiency,
    Chain[] Outputs, double[] InsideDeg, List<string> Unread, List<string> RowProblems,
    DieGroup[] Groups, ModeResult[] Odd, ModeResult[] OddWorst, double?[] Bridge, double?[] BridgeWorst,
    List<(int Device, StabilityPoint Point, ModeResult WithBridge)> Stability, FriendlyReport? Friendly,
    Grid? Level2Grid = null, string? Level2Note = null);

internal static class Devices
{
    private static string F(double v, string fmt)
    {
        string t = v.ToString(fmt, CultureInfo.InvariantCulture);
        return t.StartsWith('-') && t.Trim('-', '0', '.').Length == 0 ? t[1..] : t;
    }


    /// <summary>The first drive, at any frequency, whose point the laws do not cover (NaN); Nx when all are covered.</summary>
    private static int FirstUncovered(Grid g)
    {
        for (int xi = 0; xi < g.Nx; xi++)
            for (int fi = 0; fi < g.Nf; fi++)
                if (double.IsNaN(g.Pout[g.Index(fi, xi)])) return xi;
        return g.Nx;
    }

    /// <summary>Where level 2 stops, said in the note.</summary>
    private static string OutOfRange(Grid g)
    {
        int xi = FirstUncovered(g);
        return xi < g.Nx ? $"; drawn to drive {F(g.Drives[Math.Max(0, xi - 1)], "0.00")}, past it beyond the extracted drain swing" : "";
    }

    public static Phase3 Compute(Inputs inp, ArchitectureResult arch, double[] widths, PaProblem? idealProblem, PaProblem? kneeProblem, IReadOnlyList<double> bandF,
        Level2Laws[]? laws = null, double roptOhmMm = 80)
    {
        var pm = inp.PerMm;
        string[] names = [.. inp.Paths.Select(q => q.Path.Id)];
        var rowProblems = new List<string>();
        var outputs = new Chain[inp.Paths.Count];
        var inputs = new IReadOnlyList<Element>[inp.Paths.Count];
        var unread = new List<string>();
        for (int k = 0; k < inp.Paths.Count; k++)
        {
            outputs[k] = ChainOf(inp, names[k], pm, widths[k], rowProblems);
            var input = ChainOf(inp, names[k] + " in", null, widths[k], rowProblems);
            var els = input.All().ToList();
            els.Reverse();                                        // listed from the gate outwards; the input path runs source first
            inputs[k] = els;
            unread.AddRange(outputs[k].Unread.Concat(input.Unread).Select(s => $"{names[k]}: {s.Name} ({s.Content})"));
        }
        double f0 = arch.Centre;
        var insideDeg = outputs.Select((c, k) => Chain.LengthDeg(c.All(), f0, f0, arch.Problem.Devices[k].SwingLimit / Math.Max(arch.Problem.Devices[k].PeakCurrent, 1e-30))).ToArray();

        PaProblem? l1 = null;
        Grid? grid = null;
        string? refusal = arch.Refusal;
        var swing = new double[inp.Paths.Count];
        if (refusal is null)
        {
            try
            {
                l1 = Level1.FromIdeal(arch.Problem, widths, pm);
                var how = inp.InMatch switch { "at break point" => InputMatch.BreakPoint, "at peak" => InputMatch.Peak, _ => InputMatch.CgsOnly };
                l1 = InputMatching.Match(l1, how, arch.MatchDrive, inputs);
                grid = Evaluator.Solve(l1, arch.Grid.Frequencies, Architecture.Drives);
                int fc = Centre(grid, f0);
                for (int k = 0; k < inp.Paths.Count; k++) swing[k] = grid.GateVoltage[grid.Index(fc, grid.Nx - 1) * grid.Nd + k].Magnitude;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { refusal = e.Message; l1 = null; grid = null; }
        }

        // The ledger's off-state row: the peaking device's Cds + Cgd, absorbed, and its loss, around ideal generators.
        double offEff = double.NaN;
        if (kneeProblem is not null)
        {
            var off = InputMatching.WithOffState(kneeProblem, 1, widths[1], pm);
            var g = Evaluator.Solve(off, bandF, Architecture.Drives);
            offEff = EfficiencyViews.AtOutputPower(g, inp.Distribution).Min(v => v.AverageEfficiency);
        }

        // Dies, the odd mode and the check under drive.
        var groups = new DieGroup[inp.Paths.Count];
        var odd = new ModeResult[inp.Paths.Count];
        var oddWorst = new ModeResult[inp.Paths.Count];
        var bridge = new double?[inp.Paths.Count];
        var bridgeWorst = new double?[inp.Paths.Count];
        var stab = new List<(int, StabilityPoint, ModeResult)>();
        for (int k = 0; k < inp.Paths.Count; k++)
        {
            int dies = Math.Max(1, inp.Paths[k].Dies);
            double bias = l1 is null ? 0 : ((Level1Device)l1.Devices[k]).GateBias;
            var grp = new DieGroup
            {
                Dies = dies, DieMm = widths[k] / dies, PerMm = pm, GateL = inp.GateL * 1e-9, DrainL = inp.DrainL * 1e-9,
                GateBridge = inp.GateBridge, GateBias = bias,
            };
            groups[k] = grp;
            double full = swing[k] > 0 ? swing[k] : 4;
            var swings = Enumerable.Range(0, 11).Select(i => full * i / 10).ToArray();
            var fracs = swings.Select(a => OddMode.ConductingFraction(a, bias)).Append(1.0).Distinct().ToArray();
            var worst = grp with { PerMm = pm with { RinOhmMm = 0 } };
            if (dies > 1)
            {
                odd[k] = OddMode.Odd(grp, 1);
                oddWorst[k] = OddMode.Odd(worst, 1);
                bridge[k] = OddMode.CuringGateBridge(grp, fracs);
                bridgeWorst[k] = OddMode.CuringGateBridge(worst, fracs);
                double on = Math.Max(0, -bias);
                double[] shown = k == 0 ? [0, full] : [0, on + 0.25 * (full - on), on + 0.5 * (full - on), on + 0.75 * (full - on), full];
                foreach (var pt in OddMode.UnderDrive(grp with { GateBridge = 0 }, shown, f0))
                    stab.Add((k, pt, grp.GateBridge > 0 ? OddMode.Odd(grp, pt.GmFraction) : pt.Odd));
            }
            else
            {
                odd[k] = oddWorst[k] = new ModeResult(0, 1);
            }
        }

        FriendlyReport? friendly = null;
        if (idealProblem is not null && arch.Refusal is null)
        {
            var wp = widths[1];
            friendly = Friendly.Report(new FriendlyInput
            {
                Inside = outputs[0].All(),
                OffAdmittance = f => new Complex(pm.RoffOhmMm > 0 ? wp / pm.RoffOhmMm : 0, 2 * Math.PI * f * (pm.Cds + pm.Cgd) * wp),
                TwoWay = idealProblem with { Centre = f0 },
                Low = inp.BandRanges.Min(b => b.Low), High = inp.BandRanges.Max(b => b.High),
                Rule = inp.Rule,
            });
        }
        // Level 2 (DOH-6): the same design with each device's extracted laws, when an extraction has been run.
        Grid? grid2 = null;
        string? note2 = null;
        if (laws is not null && l1 is not null)
        {
            try
            {
                var (l2, sw2, reached) = Level2.FromLevel1(l1, laws, roptOhmMm);
                grid2 = Evaluator.Solve(l2, arch.Grid.Frequencies, Architecture.Drives);
                // Drives past the extracted drain swing come back NaN: the views read only the drives the laws cover.
                string past = OutOfRange(grid2);
                int keep = FirstUncovered(grid2);
                if (keep < grid2.Nx) grid2 = keep >= 2 ? Evaluator.Solve(l2, arch.Grid.Frequencies, [.. Architecture.Drives.Take(keep)]) : null;
                note2 = $"Level 2 gate swing at peak {string.Join(" / ", sw2.Select(v => F(v, "0.0")))} V"
                        + (reached.All(r => r) ? "" : "; " + string.Join(", ", names.Where((_, k) => !reached[k])) + " short of its level-1 current")
                        + past;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { note2 = e.Message; }
        }
        return new Phase3(l1, grid, refusal, widths, swing, offEff, outputs, insideDeg, unread, rowProblems, groups, odd, oddWorst,
            bridge, bridgeWorst, stab, friendly, grid2, note2);
    }

    /// <summary>One path's rows as a chain. An output chain starts with the device's Cds, locked; the rows follow, from the
    /// device outwards, and the access plane is the first row marked as access (none: the device itself).</summary>
    private static Chain ChainOf(Inputs inp, string path, PerMm? pm, double widthMm, List<string> problems)
    {
        var segs = new List<Segment>();
        if (pm is not null)
            segs.Add(new Segment { Name = "Cds", State = SegmentState.Locked, Elements = [Element.ShuntBranch(c: pm.Cds * widthMm)] });
        int access = pm is null ? 0 : 1;
        bool seen = false;
        for (int i = 0; i < inp.Chain.Count; i++)
        {
            var r = inp.Chain[i];
            if (r.Path != path) continue;
            var state = r.State switch { "locked" => SegmentState.Locked, "absent" => SegmentState.Absent, _ => SegmentState.Free };
            var content = r.Is switch
            {
                "line" => SegmentContent.Line, "wire array" => SegmentContent.WireArray, "Touchstone" => SegmentContent.Touchstone,
                "EM" => SegmentContent.Em, "cell" => SegmentContent.Cell, _ => SegmentContent.Element,
            };
            bool file = content is SegmentContent.Touchstone or SegmentContent.Em or SegmentContent.Cell;
            Element? e = r.Is switch
            {
                "series L" or "wire array" => r.Value > 0 ? Element.SeriesBranch(l: r.Value * 1e-9) : null,
                "shunt C" => r.Value > 0 ? Element.ShuntBranch(c: r.Value * 1e-12) : null,
                "series C" => r.Value > 0 ? Element.SeriesBranch(c: r.Value * 1e-12) : null,
                "shunt L" => r.Value > 0 ? Element.ShuntBranch(l: r.Value * 1e-9) : null,
                "line" => r.Value > 0 ? Element.Line(r.Value, r.Deg) : null,
                _ => null,
            };
            if (e is null && !file && state != SegmentState.Absent)
                problems.Add($"Row {i + 1}: {r.Is} needs a value above zero.");
            Element? shunt = null;
            if (!file && r.Extra.Trim().Length > 0)
            {
                if (ParseBranch(r.Extra) is { } b) shunt = b;
                else problems.Add($"Row {i + 1}: shunt '{r.Extra}' is not like '0.3 nH + 10 pF'.");
            }
            if (file && r.Extra.Trim().Length == 0 && state != SegmentState.Absent)
                problems.Add($"Row {i + 1}: name the {r.Is} file or cell.");
            if (r.Access && !seen) { access = segs.Count; seen = true; }
            segs.Add(new Segment
            {
                Name = r.Segment, State = state, Content = content, Elements = e is null ? [] : [e], Shunt = shunt,
                Reference = file ? r.Extra : null,
            });
        }
        return new Chain { Name = path, Segments = segs, Access = access };
    }

    /// <summary>"0.3 nH + 10 pF + 0.1 Ω": a series branch to ground.</summary>
    internal static Element? ParseBranch(string text)
    {
        double r = 0, l = 0, c = 0;
        foreach (var part in text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var t = part.Replace(" ", "");
            (string unit, double scale)[] units = [("nH", 1e-9), ("pH", 1e-12), ("uH", 1e-6), ("pF", 1e-12), ("nF", 1e-9), ("uF", 1e-6), ("Ω", 1), ("ohm", 1)];
            var u = units.FirstOrDefault(x => t.EndsWith(x.unit, StringComparison.OrdinalIgnoreCase));
            if (u.unit is null || !double.TryParse(t[..^u.unit.Length], NumberStyles.Float, CultureInfo.InvariantCulture, out double v) || v < 0) return null;
            if (u.unit.EndsWith('H')) l += v * u.scale;
            else if (u.unit.EndsWith('F')) c = c > 0 ? 1 / (1 / c + 1 / (v * u.scale)) : v * u.scale;
            else r += v * u.scale;
        }
        return Element.ShuntBranch(r, l, c);
    }

    private static int Centre(Grid g, double f0)
    {
        int best = 0;
        for (int i = 1; i < g.Nf; i++) if (Math.Abs(g.Frequencies[i] - f0) < Math.Abs(g.Frequencies[best] - f0)) best = i;
        return best;
    }

    // ── readouts ───────────────────────────────────────────────────────────────

    public static void Readouts(Inputs inp, ArchitectureResult arch, Phase3 d, JsonObject r)
    {
        var a = arch.Grid;
        string[] names = [.. inp.Paths.Select(q => q.Path.Id)];
        string m = d.Refusal is null
            ? $"{Designer.Cap(string.Join(", ", names.Zip(d.Widths, (n, w) => $"{n} {F(w, "0.0")} mm")))}\nGate swing at peak {string.Join(" / ", d.GateSwing.Select(v => F(v, "0.0")))} V\n"
              + "Ideal output network, Cds + Cgd absorbed at f0\nAssumed: per-mm values, off-state " + (inp.RoffMm > 0 ? "loss typed" : "lossless")
            : d.Refusal;
        r["devInfo"] = m;

        var rows = new List<string[]>();
        if (d.Grid is { } g)
        {
            int fi = Centre(g, arch.Centre), fa = Centre(a, arch.Centre);
            double obo = inp.PeakPower / TwoWay.Lambda(inp.OboDb);
            var (spreadI, turnI) = Curves(a, fa);
            var (spreadL, turnL) = Curves(g, fi);
            var wi = Bandwidth.WorstInBands(a, inp.BandRanges, inp.Rule);
            var wl = Bandwidth.WorstInBands(g, inp.BandRanges, inp.Rule);
            string Eff(Grid gg, int f) { var e = gg.EfficiencyAtPower(f, obo); return e.Reached ? F(100 * e.Efficiency, "0.0") : "not reached"; }
            string Worst(BandsResult w) => w.WorstPeakDb < -10 * Math.Log10(TwoWay.Lambda(inp.OboDb)) ? "not reached" : F(100 * w.WorstEfficiency, "0.0");
            rows.Add(["Peak power at f0, W", F(a.PeakPower(fa), "0"), F(g.PeakPower(fi), "0")]);
            rows.Add([$"η at {F(inp.OboDb, "0.#")} dB, f0, %", Eff(a, fa), Eff(g, fi)]);
            rows.Add([$"η at {F(inp.OboDb, "0.#")} dB, worst in band, %", Worst(wi), Worst(wl)]);
            rows.Add(["AM-AM, AM-PM at f0", $"{F(spreadI, "0.0")} dB, {F(turnI, "0")}°", $"{F(spreadL, "0.0")} dB, {F(turnL, "0")}°"]);
            rows.Add(["Gain at peak, f0, dB", "—", F(g.TransducerGainDb(fi, g.Nx - 1), "0.0")]);
            int xb = Math.Clamp((int)Math.Round((arch.MatchDrive - 0.02) / 0.02), 0, g.Nx - 1);
            for (int k = 0; k < inp.Paths.Count; k++)
            {
                var zb = g.InputImpedance[g.Index(fi, xb) * g.Nd + k];
                var zp = g.InputImpedance[g.Index(fi, g.Nx - 1) * g.Nd + k];
                rows.Add(inp.OnePath ? ["Zin at peak, Ω", "—", Designer.Z(zp)] : [$"{names[k]} Zin, break → peak, Ω", "—", $"{Designer.Z(zb)} → {Designer.Z(zp)}"]);
            }
        }
        if (d.Grid is not null && d.Level2Grid is { } g2)
        {
            int f2 = Centre(g2, arch.Centre);
            double obo2 = inp.PeakPower / TwoWay.Lambda(inp.OboDb);
            var e2 = g2.EfficiencyAtPower(f2, obo2);
            var w2 = Bandwidth.WorstInBands(g2, inp.BandRanges, inp.Rule);
            var (sp2, tu2) = Curves(g2, f2);
            int xb2 = Math.Clamp((int)Math.Round((arch.MatchDrive - 0.02) / 0.02), 0, g2.Nx - 1);
            var col = new List<string>
            {
                F(g2.PeakPower(f2), "0"), e2.Reached ? F(100 * e2.Efficiency, "0.0") : "not reached",
                w2.WorstPeakDb < -10 * Math.Log10(TwoWay.Lambda(inp.OboDb)) ? "not reached" : F(100 * w2.WorstEfficiency, "0.0"),
                $"{F(sp2, "0.0")} dB, {F(tu2, "0")}°", F(g2.TransducerGainDb(f2, g2.Nx - 1), "0.0"),
            };
            for (int k = 0; k < inp.Paths.Count; k++)
                col.Add($"{(inp.OnePath ? "" : $"{Designer.Z(g2.InputImpedance[g2.Index(f2, xb2) * g2.Nd + k])} → ")}{Designer.Z(g2.InputImpedance[g2.Index(f2, g2.Nx - 1) * g2.Nd + k])}");
            for (int i = 0; i < rows.Count && i < col.Count; i++) rows[i] = [.. rows[i], col[i]];
            r["level1"] = Designer.Table(["Quantity", "Ideal", "Level 1", "Level 2"], ["", "", "", ""], [.. rows]);
        }
        else r["level1"] = Designer.Table(["Quantity", "Ideal", "Level 1"], ["", "", ""], [.. rows]);

        var ci = new List<string>();
        for (int k = 0; k < inp.Paths.Count; k++)
            ci.Add($"{names[k]}: {F(d.InsideDeg[k], "0")}° from the generator to the last row (as a line of Ropt)");
        if (d.Unread.Count > 0) ci.Add("Not read at level 1: " + string.Join(", ", d.Unread));
        ci.AddRange(d.RowProblems);
        r["chainInfo"] = string.Join("\n", ci);

        var orows = new List<string[]>();
        for (int k = 0; k < inp.Paths.Count; k++)
        {
            var grp = d.Groups[k];
            string who = $"{names[k]} {grp.Dies} × {F(grp.DieMm, "0.0")}";
            if (grp.Dies < 2) { orows.Add([who, "none", "—", "—", "—"]); continue; }
            string Mode(ModeResult o) => o.Frequency <= 0 ? "none" : o.Grows ? $"grows, {F(o.Frequency / 1e9, "0.00")} GHz" : $"ζ {F(o.Damping, "0.000")}, {F(o.Frequency / 1e9, "0.00")} GHz";
            string Br(double? b) => b is null ? "none cures it" : b >= 1000 ? "not needed" : $"{F(b.Value, "0.0")} Ω";
            orows.Add([who, Mode(d.Odd[k]), Mode(d.OddWorst[k]), Br(d.Bridge[k]), Br(d.BridgeWorst[k])]);
        }
        r["oddMode"] = Designer.Table(["Dies, mm", "Odd mode", "Rin 0", "Bridge", "Rin 0"], ["", "full gm", "", "5 %", "5 %"], [.. orows]);

        var srows = new List<string[]>();
        foreach (var (k, pt, wb) in d.Stability)
        {
            string Mode(ModeResult o) => o.Frequency <= 0 ? "none" : o.Grows ? $"start-up {F(o.Frequency / 1e9, "0.00")} GHz" : $"ζ {F(o.Damping, "0.000")}";
            bool bias = pt.GateSwing == 0;
            srows.Add([names[k], bias ? "bias" : F(pt.GateSwing, "0.0"), F(100 * pt.GmFraction, "0"), Mode(pt.Odd),
                inp.GateBridge > 0 ? Mode(wb) : "—", bias ? F(pt.K, "0.00") : "—", bias ? F(pt.Mu, "0.00") : "—"]);
        }
        r["stability"] = Designer.Table(["Device", "Gate swing", "Conducts", "Odd mode", $"Bridge {F(inp.GateBridge, "0.#")} Ω", "K", "μ"], ["", "V", "%", "", "", "", ""], [.. srows]);

        if (d.Friendly is { } fr)
        {
            string off = fr.OffGamma > 0.9999 || !double.IsFinite(fr.OffParallelOhm) || fr.OffParallelOhm > 1e6
                ? "lossless" : $"|Γ| {F(fr.OffGamma, "0.000")}, {F(fr.OffParallelOhm, "0")} Ω across";
            r["friendly"] = Designer.Table(["Question", "Answer"], ["", ""],
            [
                ["Length to lead", $"{F(fr.LengthDeg, "0")}°"],
                ["Left: main, peaking", $"{F(fr.MainLeftDeg, "0")}° to {F(fr.MainTotalDeg, "0")}°, {F(fr.PeakLeftDeg, "0")}° to {F(fr.PeakTotalDeg, "0")}°"],
                ["Role", fr.Role],
                ["Off-state", $"{off}; turns {F(fr.OffRotationDeg, "0")}°; {F(fr.OffLossW, "0.00")} W lost"],
                ["Lead loads, Ω", $"{Designer.Z(fr.LeadLoadPeak)} → {Designer.Z(fr.LeadLoadBackoff)}"],
                ["Ceiling as main", (double.IsNaN(fr.CeilingMain) ? "one line cannot" : $"{F(100 * fr.CeilingMain, "0.0")} %") + $" (bare die {F(100 * fr.CeilingBare, "0.0")} %)"],
                ["Change inside", fr.Change == "none" ? "none helps" : $"{fr.Change}: +{F(100 * fr.ChangeGain, "0.0")} pt"],
            ]);
            r["verdict"] = fr.Verdict.Replace(". ", ".\n").Replace("; ", ";\n");
        }
        else
        {
            r["friendly"] = Designer.Table(["Question", "Answer"], ["", ""], []);
            r["verdict"] = "";
        }
    }

    /// <summary>AM-AM spread and AM-PM turn of the transfer above a tenth of full drive.</summary>
    private static (double SpreadDb, double TurnDeg) Curves(Grid g, int fi)
    {
        double lo = double.MaxValue, hi = double.MinValue, plo = double.MaxValue, phi = double.MinValue;
        Complex v0 = Complex.Zero;
        for (int xi = 0; xi < g.Nx; xi++)
        {
            if (g.Drives[xi] <= 0.1) continue;
            var v = g.LoadVoltage[g.Index(fi, xi)];
            if (v.Magnitude <= 0) continue;
            if (v0 == Complex.Zero) v0 = v;
            double gdb = 20 * Math.Log10(v.Magnitude / g.Drives[xi]);
            double ph = (v / v0).Phase * 180 / Math.PI;
            lo = Math.Min(lo, gdb); hi = Math.Max(hi, gdb); plo = Math.Min(plo, ph); phi = Math.Max(phi, ph);
        }
        return lo == double.MaxValue ? (0, 0) : (hi - lo, phi - plo);
    }

    public static string Status(Phase3 d) => d.Refusal is not null ? "attention" : "done";

    public static string StabilityStatus(Inputs inp, Phase3 d) =>
        d.Stability.Any(s => (inp.GateBridge > 0 ? s.WithBridge : s.Point.Odd).Grows) ? "attention" : "done";
}
