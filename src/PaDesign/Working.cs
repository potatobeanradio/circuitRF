using System.Globalization;

namespace CircuitRF.PaDesign;

/// <summary>One number with its working (§11.4): the formula with the present values in it, the assumptions in force, and
/// the level of device and network it was computed at.</summary>
public sealed record Working(string Quantity, string Value, string Formula, string Assumes, string Level);

/// <summary>The working behind phases 1 and 2's numbers, so each can be reproduced by hand.</summary>
public static class Explain
{
    private static string F(double v, string fmt)
    {
        string t = v.ToString(fmt, CultureInfo.InvariantCulture);
        return t.StartsWith('-') && t.Trim('-', '0', '.').Length == 0 ? t[1..] : t;
    }

    private static bool Classic(FirstNumbers n) => Math.Abs(n.Alpha - TwoWay.ClassicAlpha(n.OboDb, n.SupplyRatio)) < 1e-6;

    /// <summary>Phase 1: first numbers, the power ledger and its range, heat, and the peak allowance.</summary>
    public static IReadOnlyList<Working> Target(FirstNumbers n, ProcessSpec p, PowerPlan plan, double[]? heat, (double Db, string Binding) allowance, double paprDb)
    {
        string proc = $"{p.Name}: {F(p.Supply, "0.#")} V, {F(p.Density, "0.##")} W/mm into {F(p.RoptMm, "0.#")} Ω·mm{(p.Approximate ? " (approximate)" : "")}";
        double lam = TwoWay.Lambda(n.OboDb), bb = n.MainRopt / n.MainBackoffLoad;
        var o = new List<Working>
        {
            new("Peak power", $"{F(n.PeakPower, "0")} W ({F(n.PeakDbm, "0.0")} dBm)", $"Pavg · 10^(OBO/10) = {F(n.AveragePower, "0.#")} · 10^({F(n.OboDb, "0.##")}/10)", "peak = P3dB, where the density was rated", "specification"),
            new("Effective swing", $"{F(p.Swing, "0.0")} V", $"√(2 · W/mm · Ropt·mm) = √(2 · {F(p.Density, "0.##")} · {F(p.RoptMm, "0.#")})", proc, "process rating"),
            new("Effective knee", $"{F(p.Knee, "0.0")} V", $"supply − swing = {F(p.Supply, "0.#")} − {F(p.Swing, "0.0")}", "includes the rating's compression and loss", "process rating"),
            new("Peak current, class B", $"{F(p.ImpliedPeakPerMm, "0.00")} A/mm", $"2 · swing / Ropt·mm = 2 · {F(p.Swing, "0.0")} / {F(p.RoptMm, "0.#")}", p.CurrentAssumed ? "process maximum assumed equal (§15 q7)" : $"process maximum {F(p.PeakCurrentPerMm, "0.00")} A/mm", "process rating"),
            new("Current ratio α", F(n.Alpha, "0.000"), !Classic(n) ? "the sizes typed" : n.SupplyRatio == 1 ? $"√Λ − 1, Λ = 10^({F(n.OboDb, "0.##")}/10) = {F(lam, "0.000")}" : $"(√Λ − 1)/ν, ν = {F(n.SupplyRatio, "0.##")}", Classic(n) ? "classic two-way" : "", "§6.1 closed form"),
            new("Periphery at the rating", $"{F(n.PeripheryMm, "0.0")} mm", $"Ppk / density = {F(n.PeakPower, "0")} / {F(p.Density, "0.##")}", "before loss and derating", "level 0"),
            new("Main device", $"{F(n.MainMm, "0.0")} mm", $"Ppk·ν / ((1 + αν) · density) = {F(n.PeakPower, "0")}·{F(n.SupplyRatio, "0.##")} / ({F(1 + n.Alpha * n.SupplyRatio, "0.000")} · {F(p.Density, "0.##")})", "both devices carry the process's current per mm", "level 0"),
            new("Main Ropt", $"{F(n.MainRopt, "0.00")} Ω", $"Ropt·mm / (main mm · ν) = {F(p.RoptMm, "0.#")} / ({F(n.MainMm, "0.0")} · {F(n.SupplyRatio, "0.##")})", "", "level 0"),
            new("Main load at back-off", $"{F(n.MainBackoffLoad, "0.00")} Ω", $"Ropt / βB, βB = (1 + αν)/Λ = {F(bb, "0.000")}", "", "§6.1 closed form"),
            new("Combining-node load", $"{F(n.NodeLoad, "0.00")} Ω ({F(n.NodeRatioTo50, "0")}:1 to 50 Ω)", $"V²/(2 Ppk) = {F(p.Swing, "0.0")}² / (2 · {F(n.PeakPower, "0")})", "peaking device straight on the node", "level 0"),
        };
        o.AddRange(Ledger(plan));
        if (heat is { Length: 2 })
            o.Add(new("Heat at average power", $"main {F(heat[0], "0")} W, peaking {F(heat[1], "0")} W", "Σ signal weight · (Pdc − Pout) per device", "with the knee and the output loss; quiescent current not included", "level 0, centre"));
        o.Add(Allowance(allowance, paprDb));
        return o;
    }

    private static List<Working> Ledger(PowerPlan plan)
    {
        var o = new List<Working>();
        foreach (var r in plan.Ledger.Rows)
            o.Add(new($"Ledger: {r.Step}", $"{F(r.PeripheryMm, "0.0")} mm, {F(r.WPerMmAtConnector, "0.0")} W/mm", $"previous · 10^({F(r.AddsDb, "0.00")}/10)", r.Source == LedgerSource.Estimate ? "estimate" : "calculated", "level 0"));
        o.Add(new("Periphery range", $"{F(plan.Low, "0")} to {F(plan.High, "0")} mm", $"total · exp(±z·σ), σ = √({string.Join(" + ", plan.Ranking.Select(x => F(x.Sigma, "0.000") + "²"))})",
            $"normal, independent spreads; {F(100 * plan.Confidence, "0")} % central", "statistics"));
        return o;
    }

    private static Working Allowance((double Db, string Binding) allowance, double paprDb) =>
        new("Peak allowance", $"{F(allowance.Db, "0.0")} dB above P3dB ({allowance.Binding})", $"clipping table at {F(paprDb, "0.#")} dB PAPR", "100 MHz 256-QAM, ideal memoryless linearizer; kept as margin", "table");

    /// <summary>One path: its power, class, load and gate width, and the evaluated design.</summary>
    public static IReadOnlyList<Working> OnePath(double averagePower, double peakPower, ProcessSpec p, PowerPlan plan, LoadClass c, double heatW, (double Db, string Binding) allowance, double paprDb,
        ArchitectureResult r, ArchitectureContext ctx)
    {
        string proc = $"{p.Name}: {F(p.Supply, "0.#")} V, {F(p.Density, "0.##")} W/mm into {F(p.RoptMm, "0.#")} Ω·mm{(p.Approximate ? " (approximate)" : "")}";
        string level = $"level 0: ideal current generator{(r.Spec.Knee ? " with the process knee" : "")}, lossless lines", one = "level 1: gm, Cgs, Cgd, Cds per mm and a knee";
        return
        [
            new("Peak power", $"{F(peakPower, "0")} W ({F(10 * Math.Log10(1000 * peakPower), "0.0")} dBm)", $"Pavg · 10^(PAPR/10) = {F(averagePower, "0.#")} · 10^({F(10 * Math.Log10(peakPower / averagePower), "0.##")}/10)", $"at {F(c.Device.ConstantCompressionDb, "0.#")} dB compression", "specification"),
            new("Effective swing", $"{F(p.Swing, "0.0")} V", $"√(2 · W/mm · Ropt·mm) = √(2 · {F(p.Density, "0.##")} · {F(p.RoptMm, "0.#")})", proc, "process rating"),
            new("Quiescent current", $"{F(1000 * c.Bias.PerMm, "0")} mA/mm", $"{F(100 * c.Bias.OfMax, "0.0")} % of {F(c.Bias.MaxPerMm, "0.00")} A/mm", "constant gm above threshold", "level 0"),
            new("Conduction angle", $"{F(c.Bias.ConductionDeg, "0")}°", "2·acos(−IDQ/(Imax − IDQ))", "at the rated gate swing", "level 0"),
            new("Load", $"{Z(c.Load)} × Ropt", "between the loads for most efficiency and most power", $"contours at {F(c.Device.ConstantCompressionDb, "0.#")} dB compression, harmonics shorted", one),
            new("Power per mm there", $"{F(c.Density, "0.0")} W/mm, η {F(100 * c.At.Efficiency, "0")} %", "the device at that load and compression", "the current stops at what the rating gives at 3 dB", one),
            .. Ledger(plan),
            new("Heat at average power", $"{F(heatW, "0")} W", "Σ signal weight · (Pdc − Pout)", "with the knee and the output loss", "level 0, centre"),
            Allowance(allowance, paprDb),
            new("Worst average", $"{F(100 * r.WorstAverage, "0.0")} % at {F(r.WorstAverageAt / 1e6, "0")} MHz", $"Σ signal weight · Pout / Σ weight · Pdc at {F(ctx.AveragePower, "0.#")} W average", ctx.Signal.Description, level),
            new("Bandwidth", $"{F(100 * r.Contiguous.Fraction, "0.0")} % ({F(r.Contiguous.Low / 1e6, "0")}–{F(r.Contiguous.High / 1e6, "0")} MHz)", "contiguous band around f0", $"{r.Contiguous.Conditions}; limited by {r.Contiguous.LimitedBy.Replace("back-off efficiency", "efficiency at the average power")}", level),
            new("Roll-off for the ledger", $"{F(r.RollOffDb, "0.00")} dB", "−(worst in-band peak − specified peak), dB", "", level),
        ];
    }

    /// <summary>Phase 2: the closed forms of §6.1 and the evaluated design.</summary>
    public static IReadOnlyList<Working> Architecture(ArchitectureResult r, ArchitectureContext ctx)
    {
        var d = r.Design;
        var s = r.Spec;
        string level = $"level 0: ideal current generators{(s.Knee ? " with the process knee" : "")}, lossless lines; peaking {(s.PeakingLaw == ConductionLaw.ClassC ? "class C" : "linear from turn-on")}";
        string net = PaDesign.Architecture.IsClassic(s) && s.NodeSlope == 0
            ? $"quarter-wave inverter, peaking {(s.Path == PeakingPath.HalfWave ? "180°" : "direct")}, node ×{F(s.NodeSwing * s.NodeSwing, "0.##")}, {s.MatchSections} sections to 50 Ω"
            : $"§6.6 node solution at {F(s.NodeSwing, "0.##")}× swing, ideal load at the node, slope {F(s.NodeSlope, "0.##")}";
        return
        [
            new("βB", F(d.BreakDrive, "0.000"), $"(1 + αν)/Λ = (1 + {F(d.Alpha, "0.000")}·{F(d.Nu, "0.##")})/{F(TwoWay.Lambda(d.OboDb), "0.000")}", "", "§6.1 closed form"),
            new("θ", $"{F(d.ThetaDeg, "0.0")}°", $"sin²θ = βB(1 + αν − βB)/(1 − βB²)", s.Branch == 0 ? "branch picked by θPM" : "branch chosen", "§6.1 closed form"),
            new("Gain step", $"{F(d.GainStepDb, "0.00")} dB", $"10·log10[βB(1 + αν)]", "", "§6.1 closed form"),
            new("Z11, Z12, Z22", $"{Z(d.Z11)}, {Z(d.Z12)}, {Z(d.Z22)}", "1/βB; (1 − 1/βB)e^{jθ}/α; ν/α + (1/βB − 1)e^{j2θ}/α²", "over the main's Ropt", "§6.1 closed form"),
            new("Efficiency at the dip", $"{F(100 * r.DipEfficiency, "0.0")} %", $"Pout/Pdc at Ppk/Λ, f0 = {F(r.Centre / 1e6, "0")} MHz", "", level),
            new("Worst in the bands", $"{F(100 * r.InBands.WorstEfficiency, "0.0")} % at {F(r.InBands.WorstEfficiencyAt / 1e6, "0")} MHz", r.InBands.Conditions, s.Centre is null ? "centre chosen for the best worst case" : "centre typed", $"{level}; {net}"),
            new("Worst average", $"{F(100 * r.WorstAverage, "0.0")} % at {F(r.WorstAverageAt / 1e6, "0")} MHz", $"Σ signal weight · Pout / Σ weight · Pdc at {F(ctx.AveragePower, "0.#")} W average", ctx.Signal.Description, level),
            new("Bandwidth", $"{F(100 * r.Contiguous.Fraction, "0.0")} % ({F(r.Contiguous.Low / 1e6, "0")}–{F(r.Contiguous.High / 1e6, "0")} MHz)", "contiguous band around f0 (D-5)", $"{r.Contiguous.Conditions}; limited by {r.Contiguous.LimitedBy}", level),
            new("Roll-off for the ledger", $"{F(r.RollOffDb, "0.00")} dB", "−(worst in-band peak − specified peak), dB", "", level),
            new("Periphery vs classic", $"×{F(r.PeripheryFactor, "0.00")}", "ν(1 + α)/(1 + α_classic)", "§6.3: the main's supply is lowered", "§6.3"),
        ];
    }

    /// <summary>The driver budget's working (§8.5 item 1).</summary>
    public static Working Driver(DriverBudget b, double averagePower, double interstageDb)
        => new("Driver", $"{F(b.AverageW, "0.0")} W average, {F(b.PeakLowW, "0")}–{F(b.PeakHighW, "0")} W peak, lineup {F(100 * b.LineupLow, "0.0")}–{F(100 * b.LineupHigh, "0.0")} %",
            $"Pavg/G · 10^({F(interstageDb, "0.0")}/10); lineup = Pavg/(Pavg/η_final + Pdrv/η_drv), η_final = {F(100 * b.FinalEfficiency, "0.0")} %",
            $"final gain {F(b.GainDb, "0.#")} dB assumed (§15 q11); class-AB driver 18–22 %; headroom 1–3 dB", "budget");

    private static string Z(System.Numerics.Complex z) => $"{F(z.Real, "0.00")}{(z.Imaginary < 0 ? " − " : " + ")}j{F(Math.Abs(z.Imaginary), "0.00")}";
}
