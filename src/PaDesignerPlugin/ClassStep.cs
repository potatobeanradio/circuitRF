// Load and Class: an amplifier with one path, from its specification to its class, its load and its device. It takes the place a Doherty's architecture has.
using System.Globalization;
using System.Numerics;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class ClassStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);

    /// <summary>One candidate worked out: its class, its bands and the gate width it needs.</summary>
    private static (LoadClass Class, ArchitectureResult Arch, ArchitectureResult Ideal, PowerPlan Plan, double[] Heat) One(Inputs inp, ProcessSpec p, double idqOfMax, double slider, double compressionDb)
    {
        var ctx = inp.Context with { Process = p };
        double q = SinglePath.BiasFor(idqOfMax), mid = Math.Sqrt(ctx.Low * ctx.High);
        var c = SinglePath.Class(p, inp.PerMm, inp.CentreMode == "typed" ? inp.F0 : mid, q, slider, compressionDb);
        var spec = inp.Architecture with { Quiescent = q, Load = c.Load };
        var arch = Architecture.Evaluate(spec, ctx);
        var ideal = spec.Knee ? Architecture.Evaluate(spec with { Knee = false, Centre = arch.Centre }, ctx) : arch;
        // the die delivers the average and the output loss, with the process knee, at the centre
        double atDie = inp.AveragePower * Math.Pow(10, inp.LossDb / 10);
        var hot = Architecture.Build(spec with { Knee = true }, ctx with { AveragePower = atDie }, arch.Centre).Problem!;
        var heat = Dissipation.Average(Evaluator.Solve(hot, [arch.Centre], Architecture.Drives), 0, atDie, inp.Distribution);
        bool own = inp.RollOffFrom == "from architecture";
        var plan = PowerPlan.OnePath(inp.AveragePower * TwoWay.Lambda(inp.OboDb), p, c.Density, inp.LossDb, own ? Math.Max(0, ideal.RollOffDb) : inp.RollOffDb, inp.DieRow,
            new LedgerSpread(inp.SdDensity / 100, inp.SdLoss, inp.SdRollOff), heat[0], inp.MaxHeat, inp.Confidence / 100, own ? LedgerSource.Calculated : LedgerSource.Estimate);
        return (c, arch, ideal, plan, heat);
    }

    public static Heavy Compute(Inputs inp, Level2Laws[]? laws)
    {
        var proc = inp.Process;
        var ctx = inp.Context;
        Designer.Say("Reading the device's loads");
        var (cls, arch, ideal, plan, heat) = One(inp, proc, inp.IdqOfMax, inp.LoadAt, inp.PeakCompDb);
        double mm = inp.First.Mm > 0 ? inp.First.Mm : Math.Ceiling(10 * plan.Ledger.TotalMm) / 10;
        double power = Math.Ceiling(10 * plan.Ledger.Rows.Last(r => !OfHeat(r)).PeripheryMm) / 10;

        var knee = Architecture.Build(arch.Spec with { Knee = true }, ctx, arch.Centre).Problem;
        var free = Architecture.Build(arch.Spec with { Knee = false }, ctx, arch.Centre).Problem;
        var ledger = knee is not null && free is not null ? EfficiencyLedger.Compute(free, knee, ctx.InBand(), Architecture.Drives, inp.Distribution) : EfficiencyLedger.FromValues([]);

        // what an ideal two-way of the same peak power would do: the plot that says whether to change the type
        var two = Architecture.Build(new ArchitectureSpec { Name = "Doherty", OboDb = Math.Clamp(inp.OboDb, 3, 12), Knee = arch.Spec.Knee, MatchSections = 0 }, ctx with { AveragePower = inp.PeakPower / TwoWay.Lambda(Math.Clamp(inp.OboDb, 3, 12)) }, arch.Centre).Problem;
        var beside = two is null ? null : Evaluator.Solve(two, [arch.Centre], Architecture.Drives);

        Designer.Say("Comparing the candidates");
        var rows = new ClassResult[inp.Classes.Count];
        Parallel.For(0, rows.Length, i =>
        {
            var r = inp.Classes[i];
            var (c, a, _, p, _) = One(inp, inp.RatedProcess.At(r.Vdd), r.IdqOfMax, r.Load, r.CompressionDb);
            rows[i] = new(r, c, a, p);
        });

        double finalEff = inp.FinalEff > 0 ? inp.FinalEff / 100 : ledger.Rows.Count > 0 ? ledger.Final : 0.3;
        DriverBudget Budget(double g) => DriverBudget.Compute(inp.AveragePower, inp.PeakPower, g, finalEff, inp.InterstageDb, density: inp.DriverDensity);
        var dies = DiePlan.Compute(inp.Products, q => PowerPlan.OnePath(q.AveragePower * TwoWay.Lambda(q.OboDb), proc, cls.Density, inp.LossDb, inp.RollOffDb, inp.DieRow, new LedgerSpread(0, 0, 0), 0, 0).Ledger,
            AmplifierType.SinglePath, proc, inp.MaxPar, inp.Oversize / 100, inp.Existing, inp.CapMm);
        var dev = Devices.Compute(inp, arch, [mm], null, null, ctx.InBand(), laws, proc.RoptMm);
        return new Heavy(null, proc, plan, heat, PeakAllowance.Compute(Math.Max(8, inp.SignalPapr), inp.AclrDbc, inp.EvmPercent), dies, arch, ideal, [], [], ledger, [],
            inp.Stages == "with driver" ? Budget(inp.GainDb) : null, [.. new[] { 16.0, 14, 12, 10 }.Select(Budget)], finalEff, dev) { Mm = [mm], Used = Math.Min(1, power / mm), Class = cls, Classes = rows, Beside = beside };
    }

    private static bool OfHeat(PowerLedgerRow r) => r.Step.StartsWith("Heat", StringComparison.Ordinal);

    /// <summary>A design's Ropt: the rated load of the width its power asks for, Ω.</summary>
    public static double Ropt(Heavy h) => h.Process.RoptMm / (h.Mm[0] * h.Used);

    /// <summary>What Output Assembly's search aims at: the load, class and second harmonic chosen here.</summary>
    public static LoadTarget Target(Inputs inp, Heavy h) => new(h.Class!.Load * Ropt(h), Ropt(h), inp.SecondDeg, inp.Quiescent, h.Process.FundamentalPerMm * h.Mm[0] * h.Used, inp.PeakPower, inp.Distribution);

    // ── readouts ───────────────────────────────────────────────────────────────

    public static void Readouts(Inputs inp, Heavy h, JsonObject r)
    {
        var (c, p, a) = (h.Class!, h.Process, h.Arch);
        double mm = h.Mm[0], peak = inp.PeakPower;
        r["first"] = Designer.Table(["Quantity", "Value", "Unit"], ["", "", ""],
        [
            ["Average power", F(inp.AveragePower, "0.#"), "W"],
            ["Peak power", $"{F(peak, "0")} ({F(10 * Math.Log10(1000 * peak), "0.0")} dBm)", "W"],
            ["Periphery at rating", F(peak / p.Density, "0.0"), "mm"],
            ["Device", $"{F(mm, "0.0")}{(inp.First.Mm > 0 ? " (typed)" : "")}, Ropt {F(Ropt(h), "0.00")} Ω", "mm"],
            ["Peak current", $"{F(p.ImpliedPeakPerMm, "0.00")} class B{(p.CurrentAssumed ? " = Imax (assumed)" : "")}", "A/mm"],
        ]);
        r["classTable"] = Designer.Table(["Quantity", "Value"], ["", ""],
        [
            ["Class", $"{c.Bias.Class}, conducts {F(c.Bias.ConductionDeg, "0")}°"],
            ["Quiescent current", $"{F(100 * c.Bias.OfMax, "0.0")} % of Imax, {F(1000 * c.Bias.PerMm * h.Used, "0")} mA/mm, {F(1000 * c.Bias.PerMm * mm * h.Used, "0")} mA"],
            ["Load", $"{Designer.Z(c.Load * Ropt(h))} Ω, {F(c.Load.Magnitude, "0.00")} × Ropt"],
            ["At the peak", $"{F(c.Density * h.Used, "0.0")} W/mm, η {F(100 * c.At.Efficiency, "0")} %"],
            ["Max power", $"{F(c.Contours.MaxPower.PowerW / c.Device.WidthMm, "0.0")} W/mm, η {F(100 * c.Contours.MaxPower.Efficiency, "0")} %"],
            ["Max η", $"{F(c.Contours.MaxEfficiency.PowerW / c.Device.WidthMm, "0.0")} W/mm, η {F(100 * c.Contours.MaxEfficiency.Efficiency, "0")} %"],
            ["Device", $"{F(mm, "0.0")} mm{(inp.First.Mm > 0 ? $" (typed; needs {F(h.Plan.Ledger.TotalMm, "0.0")})" : "")}, set by {SetBy(h)}"],
            ["Heat", $"{F(h.Heat[0], "0")} W, {F(h.Heat[0] / mm, "0.0")} W/mm"],
            ["Average η, worst", $"{F(100 * a.WorstAverage, "0.0")} % at {Designer.Fq(a.WorstAverageAt)}"],
            ["η at the peak, worst", $"{F(100 * PeakEff(inp, a), "0.0")} %"],
            .. h.Beside is { } g ? new string[][] { ["Average η, ideal Doherty", $"{F(100 * g.AverageEfficiency(0, inp.AveragePower, inp.Distribution).Efficiency, "0")} % (this, ideal: {F(100 * Ideal(inp, h), "0")} %)"] } : [],
            ["Centre", $"{Designer.Fq(a.Centre)}{(a.Spec.Centre is null ? " (best)" : "")}"],
        ]);
        double ropt = Ropt(h);
        r["compareTable"] = Compare(inp, h);
        r["h2Table"] = Designer.Table(["Frequency", "Γ at 2f0", "Costs (points)", "Γ at 3f0"], ["", "", "", ""], [.. InBand(inp).Select(f =>
        {
            var z2 = SinglePath.SecondHarmonic(inp.SecondDeg, ropt, f, a.Centre);
            return new[] { Designer.Fq(f), Phase(z2, ropt), F(DrainHarmonics.Cost(z2, ropt), "0.0"), Phase(SinglePath.SecondHarmonic(inp.SecondDeg, ropt, 1.5 * f, a.Centre), ropt) };
        })]);
    }

    private static double Ideal(Inputs inp, Heavy h) => Evaluator.Solve(h.Arch.Problem, [h.Arch.Centre], Architecture.Drives).AverageEfficiency(0, inp.AveragePower, inp.Distribution).Efficiency;

    /// <summary>The bands' edges and middles.</summary>
    private static IEnumerable<double> InBand(Inputs inp) => inp.BandRanges.SelectMany(b => new[] { b.Low, (b.Low + b.High) / 2, b.High }).Distinct();

    private static string Phase(Complex z, double ropt) => $"{F(((z - ropt) / (z + ropt)).Phase * 180 / Math.PI is var deg && deg < -0.5 ? deg + 360 : deg, "0")}°";

    /// <summary>The ledger's row that made the device as wide as it is.</summary>
    private static string SetBy(Heavy h) => OfHeat(h.Plan.Ledger.Rows[^1]) ? "heat" : "peak power";

    /// <summary>The networks' least efficiency in band at the peak asked for, or at the most a frequency gives.</summary>
    public static double AtPeak(Phase4 p) => Enumerable.Range(0, p.Grid.Nf).Min(fi => p.Grid.EfficiencyAtPower(fi, Math.Min(p.Design.SpecifiedPeak, 0.999 * p.Grid.PeakPower(fi))).Efficiency);

    /// <summary>The least efficiency in band at the specified peak, or at the most power a frequency reaches.</summary>
    private static double PeakEff(Inputs inp, ArchitectureResult a)
    {
        var g = a.Grid;
        return Enumerable.Range(0, g.Nf).Where(fi => inp.BandRanges.Any(b => g.Frequencies[fi] >= b.Low - 1 && g.Frequencies[fi] <= b.High + 1))
            .Min(fi => g.EfficiencyAtPower(fi, Math.Min(inp.PeakPower, 0.999 * g.PeakPower(fi))).Efficiency);
    }

    public static JsonObject Compare(Inputs inp, Heavy h)
    {
        var all = new List<ClassResult> { new(new("present", inp.IdqOfMax, inp.LoadAt, inp.PeakCompDb, inp.First.Vdd, true, []), h.Class!, h.Arch, h.Plan) };
        all.AddRange(h.Classes.Where(x => x.Row.On));
        return new JsonObject
        {
            ["columns"] = Designer.Strings(["Name", "Class", "Load × Ropt", "W/mm", "Average η (%)", "η at peak (%)", "Periphery (mm)", "Worst peak (dB)", "Supply (V)"]),
            ["units"] = Designer.Strings(["", "", "", "", "", "", "", "", ""]),
            ["rows"] = new JsonArray([.. all.Select(x => (JsonNode)new JsonArray(x.Row.Name, $"{x.Class.Bias.Class}, {F(100 * x.Class.Bias.OfMax, "0.#")} %", Designer.Round(x.Class.Load.Magnitude, 2), Designer.Round(x.Class.Density, 1),
                Designer.Round(100 * x.Arch.WorstAverage, 1), Designer.Round(100 * PeakEff(inp, x.Arch), 1), Designer.Round(x.Plan.Ledger.TotalMm, 1), Designer.Round(x.Arch.InBands.WorstPeakDb, 2), Designer.Round(x.Row.Vdd, 1)))]),
        };
    }

    public static string Notes(Inputs inp, Heavy h)
    {
        var o = new List<string>();
        if (inp.First.Mm > 0 && inp.First.Mm < h.Plan.Ledger.TotalMm - 0.05) o.Add($"{F(inp.First.Mm, "0.0")} mm is less than the {F(h.Plan.Ledger.TotalMm, "0.0")} mm the ledger asks for.");
        foreach (var v in h.Arch.AtOutputPower.Where(v => v.LacksHeadroom).Take(3))
            o.Add($"At {Designer.Fq(v.Frequency)} the peak is {F(-v.HeadroomDb, "0.0")} dB short of {F(inp.PeakPower, "0")} W: the signal's peaks clip.");
        o.Add($"Load {Designer.Z(h.Class!.Load * Ropt(h))} Ω: {F(50 / (h.Class.Load * Ropt(h)).Magnitude, "0")}:1 to 50 Ω.");
        return string.Join("\n", o);
    }

    public static JsonArray Append(Inputs inp, string name)
    {
        var rows = new JsonArray([.. inp.Classes.Select(c => (JsonNode)c.Cells.DeepClone())]);
        rows.Add(Inputs.ClassCells(name, inp.IdqOfMax, inp.LoadAt, inp.PeakCompDb, inp.First.Vdd));
        return rows;
    }

    public static void Load(Inputs inp, JsonObject set, JsonArray messages)
    {
        if (inp.LoadRow < 1 || inp.LoadRow > inp.Classes.Count) { messages.Add(Designer.Msg("warning", $"There is no row {inp.LoadRow}.", "loadRow")); return; }
        var r = inp.Classes[inp.LoadRow - 1];
        (set["idqIn"], set["idq"], set["loadAt"], set["peakComp"], set["finalVdd"]) = ("% of Imax", Math.Round(100 * r.IdqOfMax, 2), r.Load, $"{F(r.CompressionDb, "0.##")} dB", Inputs.Volts(r.Vdd));
    }

    /// <summary>The contours of power and efficiency over the load ÷ Ropt, their best loads and the one chosen, as reflections; empty ones left out.</summary>
    public static IEnumerable<(string Name, string Label, string Color, Complex[] At)> Loads(Heavy h)
    {
        var (c, k) = (h.Class!, h.Class!.Contours);
        static Complex[] Ring(Complex at) => [.. Enumerable.Range(0, 25).Select(i => at + Complex.FromPolarCoordinates(0.025, 2 * Math.PI * i / 24))];
        return new (string, string, string, Complex[] At)[]
        {
            ("CP", "P −0.5/1/2 dB", "red", [.. new[] { 0.5, 1, 2 }.SelectMany(db => k.Contour(q => 10 * Math.Log10(q.PowerW), 10 * Math.Log10(k.MaxPower.PowerW) - db))]),
            ("CE", "η −2/5/10 points", "blue", [.. new[] { 0.02, 0.05, 0.10 }.SelectMany(e => k.Contour(q => q.Efficiency, k.MaxEfficiency.Efficiency - e))]),
            ("MP", "max P", "red", Ring(k.MaxPower.Gamma)), ("ME", "max η", "blue", Ring(k.MaxEfficiency.Gamma)), ("LD", "load", "green", Ring((c.Load - 1) / (c.Load + 1))),
        }.Where(q => q.At.Length > 0);
    }

    // ── plots ──────────────────────────────────────────────────────────────────

    /// <summary>The contours the load is chosen on, and what the second harmonic's phase costs.</summary>
    public static void Views(Inputs inp, Heavy h, JsonObject views, List<double> payload)
    {
        var c = h.Class!;
        var data = new PlotData(payload);
        var traces = new JsonArray();
        foreach (var (cube, label, _, pts) in Loads(h))
        {
            data.Axis("i" + cube, "", [.. Enumerable.Range(0, pts.Length).Select(i => (double)i)]).Cx(cube, ["i" + cube], pts);
            traces.Add(new JsonObject { ["cube"] = cube, ["label"] = label });
        }
        var k = c.Contours;
        views["classLoad"] = data.View(new JsonObject { ["title"] = $"Loads ÷ Ropt, {F(inp.PeakCompDb, "0.#")} dB compression, {Designer.Fq(k.Frequency)}", ["traces"] = traces, ["legend"] = "Below" });

        double ropt = Ropt(h);
        double[] deg = [.. Enumerable.Range(0, 73).Select(i => 5.0 * i)], fs = [.. InBand(inp)];
        var cost = new PlotData(payload).Axis("phase", "°", deg);
        var lines = new JsonArray();
        for (int i = 0; i < fs.Length; i++)
        {
            cost.Real($"C{i}", ["phase"], [.. deg.Select(d => DrainHarmonics.Cost(SinglePath.SecondHarmonic(d, ropt, fs[i], h.Arch.Centre), ropt))]);
            lines.Add(new JsonObject { ["cube"] = $"C{i}", ["label"] = Designer.Fq(fs[i]) });
        }
        cost.Axis("at", "°", [inp.SecondDeg, inp.SecondDeg]).Real("Now", ["at"], [0, 12]);
        lines.Add(new JsonObject { ["cube"] = "Now", ["label"] = "chosen", ["color"] = "gray", ["line"] = "dashed" });
        views["classH2"] = cost.View(new JsonObject
        {
            ["title"] = "Average η lost to the 2nd harmonic", ["x"] = new JsonObject { ["label"] = "Phase of Γ at 2f0 (°)", ["min"] = 0, ["max"] = 360 }, ["y"] = new JsonObject { ["label"] = "Points", ["min"] = 0, ["max"] = 12 }, ["traces"] = lines,
        });
    }
}

/// <summary>A candidate class with what it comes to.</summary>
internal sealed record ClassResult(ClassRow Row, LoadClass Class, ArchitectureResult Arch, PowerPlan Plan);
