// The driver stage (DOH-13, §8.5 and §8.6): the budget from the designed final stage's real gain, the driver's load
// contours with one slider between maximum efficiency and maximum power, the interstage with the load the Doherty's input
// moves it through, the lineup beside the final stage, and the driver's stability and second harmonic. A driver that is
// itself a Doherty is another .cpa, read through its document parameter and never copied into this one. Every number
// comes from src/PaDesign; this file lays it out.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal sealed record Phase5Drv(DriverSpec Spec, DriverContours? Contours, Complex Load, DriverPoint AtLoad, Interstage Net, Lineup Lineup,
    DriverBudget Budget, double GainPeakDb, double GainAvgDb, SplitterDesign Split, string? Referred, (double K, double Mu)[] Stability,
    double H2Dbc, bool MmFromBudget);

internal static class DriverStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
    private static string Z(Complex z) => $"{F(z.Real, "0.0")}{(z.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(z.Imaginary), "0.0")} Ω";

    /// <summary>The level-1 driver as Place writes it (a Doherty driver by reference is its own document and is not
    /// placed here), or null.</summary>
    public static PlacedDriver? Placed(Inputs inp, Phase4 p4, Phase4In q) =>
        inp.DriverDoc is null && Compute(inp, p4, q, null, []) is { Contours: not null } d && (inp.OnePath || q.Split is not null)
            ? new PlacedDriver(DriverStage.Device(d.Spec), DriverStage.Absorb(d.Spec), d.Net) { TopDrive = TopDrive(d.Lineup) } : null;

    /// <summary>The lineup bench's top driver drive: the most the driver gives at the Doherty's full drive over the
    /// frequencies where it does not limit, plus 10 %, rounded up to 0.05; 1 where it limits everywhere.</summary>
    public static double TopDrive(Lineup lu)
    {
        var free = Enumerable.Range(0, lu.Final.Nf).Select(fi => lu.At(fi, lu.Final.Nx - 1)).Where(p => !p.DriverLimits).ToArray();
        return free.Length == 0 ? 1 : Math.Min(1, Math.Ceiling(20 * 1.1 * free.Max(p => p.DriverDrive)) / 20);
    }

    private static string? _cKey, _lKey;
    private static DriverContours? _contours;
    private static Phase5Drv? _last;
    // the referred document's results, kept in memory only, keyed on its content
    private static readonly Dictionary<string, (Grid Grid, Termination Term, string Name)> Referred = [];

    /// <summary>The referred driver document's final-stage grid (its designed input, as its own panel shows), or null.</summary>
    internal static (Grid Grid, Termination Term, string Name)? ReadReferred(JsonObject? doc, JsonArray messages)
    {
        if (doc?["params"] is not JsonObject rp) return null;
        string key = rp.ToJsonString() + "|" + (doc["state"]?.ToJsonString() ?? "");
        if (Referred.TryGetValue(key, out var hit)) return hit;
        var rin = Inputs.Read(rp);
        if (rin.Bands.Count == 0 || rin.BandRanges.Count == 0) { messages.Add(Designer.Msg("error", $"{(string?)doc["name"]}: no band.")); return null; }
        var state = doc["state"];
        var (laws, _, _) = ModelStep.FromState(rin, state);
        var h = Designer.Compute(rin, laws);
        var p4 = Networks.Compute(rin, h, state);
        var q = InputStep.Compute(rin, p4, state);
        var term = ((StarNetwork)q.Now.Problem.Network).Termination;
        if (Referred.Count > 8) Referred.Clear();
        return Referred[key] = (q.Now.Grid, term, (string?)doc["name"] ?? "driver");
    }

    public static Phase5Drv? Compute(Inputs inp, Phase4 p4, Phase4In q, JsonObject? doc, JsonArray messages)
    {
        if (inp.Stages != "with driver") return null;
        var g = q.Now.Grid;
        if (g.Nd != inp.Paths.Count || g.Problem.Devices.Any(d => d is not Level1Device)) return null;
        int fc = 1, top = g.Nx - 1;
        double centre = p4.Design.Centre;
        // the driver must cover the band: the peak gain is the band's worst of the three frequencies
        double gainPk = Enumerable.Range(0, g.Nf).Min(fi => g.TransducerGainDb(fi, top));
        // the gain at the average output power, read along the drive
        double gainAvg = gainPk;
        for (int xi = 1; xi < g.Nx; xi++)
            if (g.Pout[g.Index(fc, xi)] >= inp.AveragePower)
            {
                double p0 = g.Pout[g.Index(fc, xi - 1)], p1 = g.Pout[g.Index(fc, xi)], t = p1 > p0 ? (inp.AveragePower - p0) / (p1 - p0) : 1;
                gainAvg = g.TransducerGainDb(fc, xi - 1) + t * (g.TransducerGainDb(fc, xi) - g.TransducerGainDb(fc, xi - 1));
                break;
            }
        double finalEff = g.AverageEfficiency(fc, inp.AveragePower, inp.Distribution).Efficiency;
        var budget = DriverBudget.Compute(inp.AveragePower, inp.PeakPower, gainPk, finalEff, inp.InterstageDb, density: inp.DriverDensity, averageGainDb: gainAvg);
        bool fromBudget = inp.DrvMm <= 0;
        var proc = inp.MainProcess;
        DriverSpec Spec(double w) => DriverStage.MatchInput(new()
        {
            WidthMm = w, Vdd = proc.Supply, Centre = centre, PerMm = inp.PerMm, Knee = Math.Max(proc.Knee, 0.5),
            RoptOhmMm = proc.RoptMm, DensityWPerMm = inp.DriverDensity,
        });
        double mm = fromBudget ? Math.Max(0.1, budget.MmHigh) : inp.DrvMm;
        var spec = Spec(mm);
        if (fromBudget && doc is null)
        {
            // §15 q11: the default size gives the 3 dB headroom at the chosen load, not at Ropt. The contours referred to
            // Ropt do not change with the width (every value scales with it), so one rescale is exact
            var c0 = Contours(spec, centre);
            var at = DriverStage.At(spec, DriverStage.Between(c0, inp.DrvLoad), centre);
            double was = mm;
            mm = Math.Max(0.1, Math.Ceiling(10 * mm * budget.PeakHighW / at.PowerW) / 10);
            spec = Spec(mm);
            Seed(spec, centre, c0.Scaled(mm / was));
        }
        var split = DriverStage.SplitOf(g.Problem, q.Split?.Design);
        var zinPk = split.Z0 * (1 + DriverStage.FinalInput(g, fc, split)[top]) / (1 - DriverStage.FinalInput(g, fc, split)[top]);
        var r = ReadReferred(doc, messages);
        string lkey = string.Join("|", q.Key, F(mm, "R"), F(inp.DrvLoad, "R"), F(inp.InterstageDb, "R"), F(inp.DriverDensity, "R"), F(split.LineDeg, "R"),
            F(split.PowerRatio, "R"), inp.EtBias, r is { } rr ? rr.Name + rr.Grid.GetHashCode() : "");
        if (_lKey == lkey && _last is not null) return _last;

        Phase5Drv result;
        if (r is { } rd)
        {
            // §8.6: the driver is another Doherty, read at its own termination; the interstage presents that termination
            var want = rd.Term.At(centre, rd.Grid.Problem.Centre);
            var net = DriverStage.Match(centre, zinPk, want, Worst(g, split, want));
            var lu = DriverStage.Solve(g, split, net, inp.InterstageDb, (f, _) =>
                (rd.Grid, Enumerable.Range(0, rd.Grid.Nf).MinBy(i => Math.Abs(rd.Grid.Frequencies[i] - f))));
            result = new Phase5Drv(spec, null, want, default, net, lu, budget, gainPk, gainAvg, split, rd.Name, [], double.NaN, fromBudget);
        }
        else
        {
            var cs = Contours(spec, centre);
            var load = DriverStage.Between(cs, inp.DrvLoad);
            var net = DriverStage.Match(centre, zinPk, load, Worst(g, split, load));
            var lu = DriverStage.Solve(g, split, spec, net, inp.InterstageDb);
            var stab = g.Frequencies.Select(f => DriverStage.Stability(spec, f)).ToArray();
            double h2 = DriverStage.SecondHarmonicDbc(spec, net, load, DriverStage.FinalInputSmall(g.Problem, split, 2 * centre));
            result = new Phase5Drv(spec, cs, load, DriverStage.At(spec, load, centre), net, lu, budget, gainPk, gainAvg, split, null, stab, h2, fromBudget);
        }
        _lKey = lkey; _last = result;
        return result;
    }

    /// <summary>The worst VSWR, over the band's three frequencies at full drive, between the load an interstage presents
    /// and the one wanted: which of the L-sections keeps the driver nearest its load at the band's ends.</summary>
    private static Func<Interstage, double> Worst(Grid g, SplitterDesign split, Complex wanted) => net => Enumerable.Range(0, g.Nf).Max(fi =>
    {
        var gi = DriverStage.FinalInput(g, fi, split)[g.Nx - 1];
        var z = net.LoadAt(split.Z0 * (1 + gi) / (1 - gi), g.Frequencies[fi]);
        double m = ((z - wanted) / (z + Complex.Conjugate(wanted))).Magnitude;
        return (1 + m) / (1 - m);
    });

    private static string CKey(DriverSpec spec, double centre) => string.Join("|", F(spec.WidthMm, "R"), F(centre, "R"), spec.PerMm.ToString(), F(spec.Vdd, "R"),
        F(spec.Knee, "R"), F(spec.RoptOhmMm, "R"), F(spec.DensityWPerMm, "R"));

    private static DriverContours Contours(DriverSpec spec, double centre)
    {
        string ckey = CKey(spec, centre);
        if (_cKey != ckey || _contours is null) { _contours = DriverStage.Contours(spec, centre); _cKey = ckey; }
        return _contours;
    }

    private static void Seed(DriverSpec spec, double centre, DriverContours c) { _contours = c; _cKey = CKey(spec, centre); }

    /// <summary>R-doh13-3: the lineup as one Amplifier block of an RF Chain Budget, written into the staging folder and
    /// opened there: its AM-AM at the centre as a table beside the chain (Model=Table), the small-signal gain, and the DC
    /// power and input power at the average output power. The amplifier is noiseless (NF blank).</summary>
    public static void Export(Inputs inp, Phase5Drv? d, JsonArray messages)
    {
        if (d is null) { messages.Add(Designer.Msg("warning", "Chain Budget needs Stages: with driver.")); return; }
        if (Designer.Staging is null) { messages.Add(Designer.Msg("error", "Chain Budget works inside circuitRF.")); return; }
        var g = d.Lineup.Final;
        int fc = Enumerable.Range(0, g.Nf).MinBy(i => Math.Abs(g.Frequencies[i] - g.Problem.Centre));
        ChainBlock b;
        try { b = ChainBlock.From(d.Lineup, fc, inp.AveragePower); }
        catch (InvalidOperationException e) { messages.Add(Designer.Msg("warning", e.Message)); return; }
        string name = CircuitStep.Name(inp), table = $"{name} AM-AM.csv";
        var csv = new System.Text.StringBuilder("Pin [dBm], Pout [dBm]\n");
        for (int i = 0; i < b.PinDbm.Length; i++) csv.Append(F(b.PinDbm[i], "R")).Append(", ").Append(F(b.PoutDbm[i], "R")).Append('\n');
        File.WriteAllText(Path.Combine(Designer.Staging, table), csv.ToString());
        var stage = new JsonObject
        {
            ["Gain"] = F(b.GainDb, "R"), ["NF"] = "", ["Model"] = "Table", ["File"] = table,
        };
        if (double.IsFinite(b.PdcAverageW)) stage["Pdc"] = F(b.PdcAverageW, "R");
        var chain = new JsonObject
        {
            ["FormatVersion"] = 2, ["FrequencyHz"] = b.Frequency,
            ["InputPowerDbm"] = double.IsFinite(b.PinAverageDbm) ? Math.Round(b.PinAverageDbm, 3) : b.PinDbm[0],
            ["Stages"] = new JsonArray(new JsonObject { ["Name"] = name, ["Part"] = "Amp", ["Parameters"] = stage }),
        };
        string file = Path.Combine(Designer.Staging, name + ".cchain");
        File.WriteAllText(file, chain.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        string? refused = Designer.Open?.Invoke(Path.GetFileName(file));
        messages.Add(Designer.Msg("info", refused is null && Designer.Open is not null
            ? $"{name}.cchain opened: save it with its table."
            : $"{name}.cchain staged ({refused ?? "not opened"})."));
    }

    public static void Readouts(Inputs inp, Phase5Drv? d, JsonObject ro)
    {
        if (d is null)
        {
            ro["drvInfo"] = inp.Stages == "with driver" ? "Needs the output assembly." : "Stages: final only.";
            ro["lineup"] = Empty(); ro["drvChecks"] = Empty();
            return;
        }
        var b = d.Budget;
        var g = d.Lineup.Final;
        int fc = 1, top = g.Nx - 1;
        // the budget's own row, now from the designed final stage
        if (ro["driver"] is JsonObject dt && dt["rows"] is JsonArray rows)
        {
            // the assumed gain's row gives way to the real one; a reference row keeps its gain as its label
            for (int i = rows.Count - 1; i >= 0; i--)
                if ((string?)rows[i]![0] is { } lab && lab.EndsWith(" (assumed)", StringComparison.Ordinal))
                {
                    if (i < 4) rows[i]![0] = lab[..^" (assumed)".Length];
                    else rows.RemoveAt(i);
                }
            rows.Add(new JsonArray($"{F(d.GainPeakDb, "0.0")} dB (output assembly, worst)", Designer.Round(b.AverageW, 1), $"{F(b.PeakLowW, "0")} to {F(b.PeakHighW, "0")}",
                $"{F(b.MmLow, "0.0")} to {F(b.MmHigh, "0.0")}", $"{F(100 * b.LineupLow, "0.0")} to {F(100 * b.LineupHigh, "0.0")}"));
        }
        var lines = new List<string>();
        if (d.Referred is { } name)
            lines.Add($"Driver: {name} (Doherty), at {Z(d.Load)}.");
        else
        {
            lines.Add($"{F(d.Spec.WidthMm, "0.0")} mm{(d.MmFromBudget ? " (3 dB headroom here)" : "")}, class AB; final's per-mm values (assumed)");
            if (d.Contours is { } c)
                lines.Add($"Max P {F(c.MaxPower.PowerW, "0")} W at {Z(c.MaxPower.Z)}; max η {F(100 * c.MaxEfficiency.Efficiency, "0")} % at {Z(c.MaxEfficiency.Z)}");
            string cover = d.AtLoad.PowerW >= b.PeakHighW ? "covers 3 dB" : d.AtLoad.PowerW >= b.PeakLowW ? "covers 1 dB only" : "short of 1 dB";
            lines.Add($"Load {Z(d.Load)}: {F(d.AtLoad.PowerW, "0")} W, η {F(100 * d.AtLoad.Efficiency, "0")} %, {F(d.AtLoad.GainDb, "0.0")} dB; needs {F(b.PeakLowW, "0")} to {F(b.PeakHighW, "0")} W: {cover}");
        }
        lines.Add("Interstage: " + string.Join(", ", d.Net.Elements.Select(Part)));
        ro["drvInfo"] = string.Join("\n", lines);

        // the lineup: each stage at the centre, and the lineup at the band's ends
        var lu = d.Lineup;
        double avg = inp.AveragePower;
        var rowsL = new JsonArray();
        double finAvg = g.AverageEfficiency(fc, avg, inp.Distribution).Efficiency, totAvg = lu.Total.AverageEfficiency(fc, avg, inp.Distribution).Efficiency;
        var p0 = lu.At(fc, 0); var pk = lu.At(fc, top);
        double drvAvgEff = finAvg > 0 && totAvg > 0 ? b.AverageW / (avg / totAvg - avg / finAvg) : double.NaN;
        rowsL.Add(new JsonArray(d.Referred is null ? "Driver" : $"Driver ({d.Referred})", Designer.Round(pk.DriverGainDb, 1), Designer.Round(pk.DriverGainDb - p0.DriverGainDb, 2),
            Designer.Round(pk.DriverPhaseDeg, 1), Designer.Round(100 * (pk.DriverPdcW > 0 ? Math.Min(pk.PinW * Math.Pow(10, pk.DriverGainDb / 10), 1e9) / pk.DriverPdcW : 0), 1), Designer.Round(100 * drvAvgEff, 1)));
        rowsL.Add(new JsonArray("Final", Designer.Round(g.TransducerGainDb(fc, top), 1), Designer.Round(g.TransducerGainDb(fc, top) - g.TransducerGainDb(fc, 0), 2),
            Designer.Round(Math.IEEERemainder(g.PhaseDeg(fc, top) - g.PhaseDeg(fc, 0), 360), 1), Designer.Round(100 * g.Efficiency(fc, top), 1), Designer.Round(100 * finAvg, 1)));
        for (int fi = 0; fi < g.Nf; fi++)
        {
            var a = lu.At(fi, 0); var z = lu.At(fi, top);
            string label = fi == fc ? "Lineup" : $"Lineup {Designer.Fq(g.Frequencies[fi])}";
            rowsL.Add(new JsonArray(label + (z.DriverLimits ? " (limits)" : ""), Designer.Round(z.GainDb, 1), Designer.Round(z.GainDb - a.GainDb, 2), Designer.Round(z.PhaseDeg, 1),
                Designer.Round(100 * lu.Total.Efficiency(fi, top), 1), Designer.Round(100 * lu.Total.AverageEfficiency(fi, avg, inp.Distribution).Efficiency, 1)));
        }
        ro["lineup"] = new JsonObject
        {
            ["columns"] = Designer.Strings([$"At {Designer.Fq(g.Frequencies[fc])}", "Gain", "AM-AM", "AM-PM", "η peak", "η avg"]),
            ["units"] = Designer.Strings(["", "dB", "dB", "°", "%", "%"]), ["rows"] = rowsL,
        };

        var chk = new JsonArray();
        for (int fi = 0; fi < d.Stability.Length; fi++)
            chk.Add(new JsonArray($"Driver K, μ at {Designer.Fq(g.Frequencies[fi])}", $"{F(d.Stability[fi].K, "0.00")}, {F(d.Stability[fi].Mu, "0.00")}",
                d.Stability[fi].Mu > 1 ? "stable" : "potentially unstable"));
        if (double.IsFinite(d.H2Dbc)) chk.Add(new JsonArray($"Driver H2 into the {(inp.OnePath ? "final" : "splitter")}", $"{F(d.H2Dbc, "0")} dBc", "a gate source (§8.4)"));
        // how far the Doherty pulls the driver's load from back-off to peak (VSWR between the two loads)
        int xb = Enumerable.Range(0, g.Nx).MinBy(xi => Math.Abs(g.Pout[g.Index(fc, xi)] - avg));
        var zb = lu.At(fc, xb).DriverLoad; var zp = lu.At(fc, top).DriverLoad;
        var sv = ((zp - zb) / (zp + Complex.Conjugate(zb))).Magnitude;
        chk.Add(new JsonArray("Load pull, average to peak", $"VSWR {F((1 + sv) / (1 - sv), "0.00")}", $"{Z(zb)} → {Z(zp)}"));
        bool limits = Enumerable.Range(0, g.Nf).Any(fi => lu.At(fi, top).DriverLimits);
        chk.Add(new JsonArray("Driver limits the peak", limits ? "yes" : "no", limits ? "larger driver or load nearer max P" : ""));
        // the efficiency ledger's driver row, now the lineup's (worst over the band)
        if (ro["effLedger"] is JsonObject el && el["rows"] is JsonArray er)
            for (int i = 0; i < er.Count; i++)
                if ((string?)er[i]![0] == "lineup with the driver")
                {
                    double wl = Enumerable.Range(0, g.Nf).Min(fi => lu.Total.AverageEfficiency(fi, avg, inp.Distribution).Efficiency);
                    double wf = Enumerable.Range(0, g.Nf).Min(fi => g.AverageEfficiency(fi, avg, inp.Distribution).Efficiency);
                    er[i] = new JsonArray("lineup with the driver", Designer.Round(100 * wl, 1), Designer.Round(100 * (wl - wf), 1), "Driver");
                }
        ro["drvChecks"] = new JsonObject { ["columns"] = Designer.Strings(["Check", "Value", ""]), ["units"] = Designer.Strings(["", "", ""]), ["rows"] = chk };
    }

    private static string Part(Element e) => e.Kind == ElementKind.Shunt
        ? (e.C > 0 ? $"shunt {F(e.C * 1e12, "0.00")} pF" : $"shunt {F(e.L * 1e9, "0.00")} nH")
        : (e.L > 0 ? $"series {F(e.L * 1e9, "0.00")} nH" : $"series {F(e.C * 1e12, "0.00")} pF");

    private static JsonObject Empty() => new() { ["columns"] = Designer.Strings([""]), ["units"] = Designer.Strings([""]), ["rows"] = new JsonArray() };

    /// <summary>The driver's contours with the load the Doherty moves it through (§8.5 items 2 and 3), referred to its Ropt.</summary>
    public static void Views(Inputs inp, Phase5Drv? d, JsonObject views, List<double> payload)
    {
        if (d is null) return;
        var data = new PlotData(payload);
        var traces = new JsonArray();
        double r0 = d.Contours?.Ropt ?? d.Load.Real;
        Complex Gam(Complex z) => (z - r0) / (z + r0);
        void Add(string cube, string label, Complex[] pts)
        {
            if (pts.Length == 0) return;
            data.Axis("i" + cube, "", [.. Enumerable.Range(0, pts.Length).Select(i => (double)i)]).Cx(cube, ["i" + cube], pts);
            traces.Add(new JsonObject { ["cube"] = cube, ["label"] = label });
        }
        Complex[] Ring(Complex c, double r = 0.025) => [.. Enumerable.Range(0, 25).Select(i => c + Complex.FromPolarCoordinates(r, 2 * Math.PI * i / 24))];
        if (d.Contours is { } c)
        {
            Add("CP", "P −0.5/1/2 dB", [.. new[] { 0.5, 1, 2 }.SelectMany(db => c.Contour(p => 10 * Math.Log10(p.PowerW), 10 * Math.Log10(c.MaxPower.PowerW) - db))]);
            Add("CE", "η −2/5/10 pt", [.. new[] { 0.02, 0.05, 0.10 }.SelectMany(e => c.Contour(p => p.Efficiency, c.MaxEfficiency.Efficiency - e))]);
            double gmax = c.Points.Where(p => double.IsFinite(p.GainDb)).Max(p => p.GainDb);
            Add("CG", "gain −1/2/3 dB", [.. new[] { 1.0, 2, 3 }.SelectMany(db => c.Contour(p => p.GainDb, gmax - db))]);
            Add("MP", "max P", Ring(c.MaxPower.Gamma));
            Add("ME", "max η", Ring(c.MaxEfficiency.Gamma));
        }
        Add("LD", "load", Ring(Gam(d.Load)));
        var g = d.Lineup.Final;
        for (int fi = 0; fi < g.Nf; fi++)
            Add($"PA{fi}", $"moving load {Designer.Fq(g.Frequencies[fi])}", [.. Enumerable.Range(0, g.Nx).Select(xi => Gam(d.Lineup.At(fi, xi).DriverLoad))]);
        views["drvSmith"] = data.View(new JsonObject
        {
            ["title"] = $"Driver loads ÷ {F(r0, "0.0")} Ω{(d.Contours is null ? "" : $", contours at P1dB, {Designer.Fq(d.Contours.Frequency)}")}", ["traces"] = traces, ["legend"] = "Below",
        });
    }

    public static string? Changed(JsonObject msg, Inputs inp)
        => (string?)msg["type"] == "event" && (string?)msg["kind"] == "reference" && inp.DriverDoc is not null
            ? $"{(string?)inp.DriverDoc["name"] ?? "Driver"} changed: lineup updated." : null;
}
