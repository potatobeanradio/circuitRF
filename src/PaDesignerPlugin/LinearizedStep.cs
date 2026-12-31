// Phase 6 (DOH-15, §9.3): linearized efficiency. L1 and L2 come from the phase-4 grid (and the lineup's, with a driver);
// L3 and L4 from circuitRF's DPD analysis on the placed design's DPD bench, run by Run DPD and kept in the state as run15, or run15em on 3D EM.
// Every number comes from src/PaDesign or from the run; this file lays them out, on the step, the ledger and the scoreboard.
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class LinearizedStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
    private static string Mhz(double f) => F(f / 1e6, "0");

    /// <summary>L1 and L2 inside the bands, and the band's linearized answer: at the specified power (worst η where every
    /// frequency meets the limits, else the largest shortfall) and at the highest power every frequency meets them.</summary>
    internal sealed record Answer(L2Point[] Points, double WorstL1, L2Point? Short, double WorstAtSpec, double MaxAverage, double EffAtMax,
        double AtP3dBAverage, double EffAtP3dB, double AllowanceDb, string Binding);

    internal static Answer Band(Grid g, Inputs inp, double? average)
    {
        var lim = new LinearityLimits(inp.AclrDbc, inp.EvmPercent);
        var all = Linearized.L2(g, inp.Distribution, average, lim);
        var keep = all.Where(p => inp.BandRanges.Any(b => p.Frequency >= b.Low * (1 - 1e-12) && p.Frequency <= b.High * (1 + 1e-12))).ToArray();
        if (keep.Length == 0) keep = all;
        var idx = keep.Select(p => Array.IndexOf(g.Frequencies, p.Frequency)).ToArray();
        var shortest = keep.Where(p => !p.Met).OrderByDescending(p => p.ShortfallDb).FirstOrDefault();
        double max = keep.Min(p => p.MaxAverage), p3 = keep.Min(p => p.AtP3dB.Average);
        double At(double w) => idx.Min(fi => g.AverageEfficiency(fi, w, inp.Distribution).Efficiency);
        var allow = PeakAllowance.Compute(Linearized.PaprDb(inp.Distribution), lim.AclrDbc, lim.EvmPercent);
        return new Answer(keep, keep.Min(p => p.Efficiency), shortest, keep.Min(p => p.Efficiency), max, At(max), p3, At(p3), allow.Db, allow.Binding);
    }

    /// <summary>The step's readouts, its status, the ledger's linearized rows and the scoreboard's.</summary>
    public static void Readouts(Inputs inp, Phase4 p4, Phase5Drv? drv, JsonNode? state, JsonObject ro, JsonObject steps)
    {
        bool fixedPower = inp.View92 == "at output power";
        var a = Band(p4.Grid, inp, fixedPower ? inp.AveragePower : null);
        var lu = drv is null ? null : Band(drv.Lineup.Total, inp, fixedPower ? inp.AveragePower : null);
        // the run on what is chosen here, and never the other's in its place
        var run = state?[inp.DpdEm ? "run15em" : "run15"] as JsonObject;
        string runOn = inp.DpdEm ? ", " + EmStep.RanOn(run) : "";

        // the table: a few frequencies across the bands, the worst L2 among them
        var pts = a.Points;
        var pick = Enumerable.Range(0, Math.Min(7, pts.Length)).Select(i => pts[(int)Math.Round(i * (pts.Length - 1) / Math.Max(1.0, Math.Min(7, pts.Length) - 1))]).ToList();
        if (a.Short is { } s0 && !pick.Contains(s0)) pick.Add(s0);
        pick = [.. pick.Distinct().OrderBy(p => p.Frequency)];
        var rows = new JsonArray();
        foreach (var p in pick)
            rows.Add(new JsonArray(Mhz(p.Frequency), F(p.PeakPower, "0"), p.ClipDb > 0.005 ? F(p.ClipDb, "0.0") : "—", (p.Beyond ? "≈" : "") + F(p.AclrDbc, "0"),
                F(p.EvmPercent, "0.0"), F(100 * p.Efficiency, "0.0"), p.Met ? "met" : "clipped", F(p.MaxAverage, "0"), F(100 * p.EfficiencyAtMax, "0.0")));
        ro["linTable"] = new JsonObject
        {
            ["columns"] = Designer.Strings(["MHz", "Pk W", "Clip dB", "ACLR", "EVM %", "η %", "L2", "Max W", "η %"]),
            ["units"] = Designer.Strings(["", "", "", "", "", "", "", "", ""]),
            ["rows"] = rows,
        };

        var info = new List<string>
        {
            $"{F(Linearized.PaprDb(inp.Distribution), "0.#")} dB PAPR; ACLR {F(inp.AclrDbc, "0")} dBc, EVM {F(inp.EvmPercent, "0.#")} %; " + (fixedPower ? $"{F(inp.AveragePower, "0")} W average" : "each actual peak less the PAPR"),
            $"L2: perfect linearizer, peak {F(a.AllowanceDb, "0.0")} dB past P3dB ({a.Binding}, clipping table).",
            a.Short is { } s
                ? $"At {F(inp.AveragePower, "0")} W: not met, {F(s.ShortfallDb, "0.0")} dB short at {Mhz(s.Frequency)} MHz."
                : $"At {F(inp.AveragePower, "0")} W: η {F(100 * a.WorstAtSpec, "0.0")} %.",
            $"Highest: {F(a.MaxAverage, "0")} W, η {F(100 * a.EffAtMax, "0.0")} %. Peak at P3dB (assumed): {F(a.AtP3dBAverage, "0")} W, η {F(100 * a.EffAtP3dB, "0.0")} %.",
        };
        if (lu is not null)
            info.Add(lu.Short is { } ls
                ? $"Lineup: not met, {F(ls.ShortfallDb, "0.0")} dB short at {Mhz(ls.Frequency)} MHz; highest {F(lu.MaxAverage, "0")} W, η {F(100 * lu.EffAtMax, "0.0")} %."
                : $"Lineup: η {F(100 * lu.WorstAtSpec, "0.0")} % at {F(inp.AveragePower, "0")} W; highest {F(lu.MaxAverage, "0")} W, η {F(100 * lu.EffAtMax, "0.0")} %.");
        ro["linInfo"] = string.Join("\n", info);
        ro["l4Info"] = (string?)run?["conditions"] ?? $"Run DPD: the placed design at the average power, on the {(inp.DpdEm ? EmStep.EmModel : EmStep.EqModel)}.";

        // L3 and L4: the last DPD run, both states at the same output power
        var l4 = new JsonArray();
        double? l4Eff = null, l3Eff = null;
        bool l4Met = false;
        string l4Note = "", l3Note = "";
        if (run?["states"] is JsonArray states)
            foreach (var st in states.OfType<JsonObject>())
            {
                string name = (string?)st["name"] ?? "";
                double pout = (double?)st["poutDbm"] ?? double.NaN, de = (double?)st["de"] ?? double.NaN, acpr = (double?)st["acpr1"] ?? double.NaN, evm = (double?)st["evm"] ?? double.NaN;
                bool met = acpr <= inp.AclrDbc && evm <= inp.EvmPercent;
                l4.Add(new JsonArray(name, F(pout, "0.00"), F(de, "0.0"), F(acpr, "0.0"), F(evm, "0.00"), met ? "met" : "not met"));
                string note = $"ACPR1 {F(acpr, "0")} dBc, EVM {F(evm, "0.0")} %";
                if (name.StartsWith("L3", StringComparison.Ordinal)) { l3Eff = de / 100; l3Note = note; }
                else { l4Eff = de / 100; l4Met = met; l4Note = note; }
            }
        ro["l4Table"] = new JsonObject
        {
            ["columns"] = Designer.Strings(["", "Pout dBm", "η %", "ACPR1 dBc", "EVM %", "Limits"]),
            ["units"] = Designer.Strings(["", "", "", "", "", ""]),
            ["rows"] = l4,
        };
        steps["linearized"] = l4Eff is null ? "notStarted" : l4Met ? "done" : "attention";

        // the ledger: phase 6's rows replace its placeholder, and it ends on linearized efficiency
        if (ro["effLedger"]?["rows"] is JsonArray er)
        {
            int at = -1;
            for (int i = 0; i < er.Count; i++) if ((string?)er[i]![0] == "back-off for ACLR after DPD") at = i;
            double prev = double.NaN;
            for (int i = (at < 0 ? er.Count : at) - 1; i >= 0 && double.IsNaN(prev); i--)
                if (er[i]![1] is JsonValue jv && jv.TryGetValue<double>(out double pv)) prev = pv / 100;
            var add = new List<JsonArray>
            {
                Row("L1 signal on the CW curve", a.WorstL1, ref prev, "Linearized"),
                a.Short is { } s2
                    ? new JsonArray("L2 perfect linearizer, clipped at P3dB", "not met", null, $"Linearized, {F(s2.ShortfallDb, "0.0")} dB short at {Mhz(s2.Frequency)} MHz")
                    : Row("L2 perfect linearizer, clipped at P3dB", a.WorstAtSpec, ref prev, "Linearized"),
            };
            string fc = run is null ? "" : $" ({F(((double?)run["f"] ?? 0) / 1e6, "0")} MHz{runOn})";
            add.Add(l3Eff is { } e3 ? Row($"L3 envelope, no DPD{fc}", e3, ref prev, l3Note) : new JsonArray("L3 envelope, no DPD", null, null, "Run DPD"));
            add.Add(l4Eff is { } e4 ? Row($"L4 envelope with DPD{fc}", e4, ref prev, $"{l4Note}{(l4Met ? "" : ", not met")}") : new JsonArray("L4 envelope with DPD", null, null, "Run DPD"));
            if (at >= 0) er.RemoveAt(at);
            int ins = at < 0 ? er.Count : at;
            foreach (var r in add) er.Insert(ins++, r);
            // with a driver the ledger ends on the lineup's linearized efficiency (L2's; L4 runs the final stage)
            if (lu is not null)
                for (int i = 0; i < er.Count; i++)
                    if ((string?)er[i]![0] == "lineup with the driver")
                    {
                        er.RemoveAt(i);
                        er.Add(lu.Short is { } ls2
                            ? new JsonArray("lineup with the driver, linearized", "not met", null, $"Linearized, L2, {F(ls2.ShortfallDb, "0.0")} dB short")
                            : new JsonArray("lineup with the driver, linearized", Designer.Round(100 * lu.WorstAtSpec, 1), double.IsFinite(prev) ? Designer.Round(100 * (lu.WorstAtSpec - prev), 1) : null, "Linearized, L2"));
                        break;
                    }
        }

        // the scoreboard: what the linearized signal meets and at what efficiency, L4 when it has run, else L2
        if (ro["score"]?["rows"] is JsonArray board)
        {
            string need = $"{F(inp.AclrDbc, "0")} dBc, {F(inp.EvmPercent, "0.#")} %";
            if (l4Eff is { } e)
            {
                board.Add(new JsonArray("ACLR, EVM after DPD", Designer.Judged(l4Met ? "met" : "not met", l4Met ? "good" : "bad"), need, $"Linearized, L4{fc0()}"));
                board.Add(new JsonArray("Linearized average η", $"{F(100 * e, "0")} %", "—", $"Linearized, L4{fc0()}"));
            }
            else
            {
                board.Add(new JsonArray("ACLR, EVM after DPD", a.Short is { } s3 ? Designer.Judged($"{F(s3.ShortfallDb, "0.0")} dB short", Designer.Grade(s3.ShortfallDb, 0.5, 1.5)) : Designer.Judged("met", "good"),
                    need, "Linearized, L2"));
                board.Add(new JsonArray("Linearized average η", a.Short is null ? $"{F(100 * a.WorstAtSpec, "0")} %" : "—", "—", "Linearized, L2"));
            }
            steps["score"] = Designer.Worst(board);
        }

        string fc0() => run is null ? "" : $", {F(((double?)run["f"] ?? 0) / 1e6, "0")} MHz{runOn}";
    }

    private static JsonArray Row(string label, double v, ref double prev, string from)
    {
        var r = new JsonArray(label, Designer.Round(100 * v, 1), double.IsFinite(prev) ? Designer.Round(100 * (v - prev), 1) : null, from);
        prev = v;
        return r;
    }
}
