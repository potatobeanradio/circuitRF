// What the amplifier does on average with a modulated signal: one circuit-envelope run at each frequency with the chosen carrier, its crest reduced, at the
// average output power, and nothing correcting it. The DPD analysis with no iterations does just that: it reduces the crest, finds the drive that gives the
// power and runs the envelope once. Kept in the state as average, or as averageEm where it ran on the 3D EM
// solves, for the report's slide.
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class AverageStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
    private static string Mhz(double f) => F(f / 1e6, "0");
    /// <summary>A module's driver supply, where its bench has a probe on it.</summary>
    private const string Driver = "IDRV";
    /// <summary>The output power's own distribution is kept in this many equal parts.</summary>
    private const int Parts = 200;

    /// <summary>The benches this runs on: the board's, or the module's and its final stage's alone.</summary>
    internal static List<(string Label, PlacedCell Bench)> Benches(string name, bool module, IReadOnlyList<PlacedCell> cells)
    {
        var list = new List<(string, PlacedCell)>();
        void Take(string label, string cell) { if (cells.FirstOrDefault(c => c.Name == cell + "_dpd") is { } c) list.Add((label, c)); }
        if (module) { Take("Line-up", PaModule.Product(name)); Take("Final stage alone", PaModule.Final(name)); }
        else Take("", name + "_board");
        return list;
    }

    private const double SymbolS = 36e-6;
    /// <summary>The bench with one OFDM symbol in place of its record.</summary>
    private static string Short(string cnl)
    {
        cnl = System.Text.RegularExpressions.Regex.Replace(cnl, @"(SCS=30kHz;Mod=64QAM;)(Symbols=\d+;)?", "$1Symbols=1;");
        cnl = System.Text.RegularExpressions.Regex.Replace(cnl, @"(?m)^(analysis ENV1 type=env Stop=)\S+", "${1}" + F(SymbolS, "R"));
        return System.Text.RegularExpressions.Regex.Replace(cnl, @" Record=\S+", "");
    }

    /// <summary>A DPD bench whose correction is left off.</summary>
    internal static string Uncorrected(string cnl) => System.Text.RegularExpressions.Regex.Replace(cnl, @"(?m)^(analysis DPD1 .*\bIterations=)\S+", "${1}0");

    public static JsonObject? Run(JsonNode? id, Inputs inp, Phase4 p4, Phase4In q, JsonNode? state, JsonArray messages)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Run works inside circuitRF.")); return null; }
        var spec = CircuitStep.Spec(inp, p4, q);
        bool module = ModuleStep.On(inp);
        List<(string Label, PlacedCell Bench)> benches;
        EmStep.Solves? on = null;
        try
        {
            var cells = module ? ModuleStep.Cells(inp, spec)
                : spec.Packaged is not null && Networks.PackagedPlan(inp, Designer.HeavyNow!, id) is { } plan ? PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, plan, spec)) : [];
            benches = Benches(CircuitStep.Name(inp), module, cells);
            if (inp.DpdEm && (on = CircuitStep.Solved(inp, p4, spec, cells, state, messages)) is null) return null;
        }
        catch (ArgumentException e) { messages.Add(Designer.Msg("warning", e.Message)); return null; }
        double ms = 1e3 * spec.Dpd!.Carrier.RecordS;
        if (inp.AverageOverSymbol) ms = 1e3 * SymbolS;
        if (benches.Count == 0) { messages.Add(Designer.Msg("warning", "Average performance needs the design on its board: Tune and Design board first.")); return null; }
        double mid = (p4.Spec.Low + p4.Spec.High) / 2;
        double[] fs = inp.DpdAt == "Centre" ? [mid] : [p4.Spec.Low, mid, p4.Spec.High];
        var sets = new JsonArray();
        int done = 0;
        foreach (var (label, bench) in benches)
        {
            string design = CircuitStep.DesignOf(bench.Cnl);
            var (stands, missing) = PlacedBench.Read(id, state, CircuitStep.PlacedDpd(inp, bench.Name, on), bench.Cnl, on);
            if (stands is null) { messages.Add(Designer.Msg("error", missing!)); return null; }
            // the placed bench without its correction
            var run = bench with { Cnl = Uncorrected(inp.AverageOverSymbol ? Short(stands.Cnl) : stands.Cnl) };
            JsonArray? runs = new JsonArray();
            foreach (double f in fs)
            {
                Designer.Say($"{(label.Length > 0 ? label + ", " : "")}{Mhz(f)} MHz: {done + 1} of {fs.Length * benches.Count}", (double)done++ / (fs.Length * benches.Count));
                if (One(id, inp, run, f, messages) is not { } one) { runs = null; break; }
                runs.Add(one);
            }
            // one that failed has said so; what the others gave is kept
            if (runs is null) continue;
            var set = new JsonObject { ["label"] = label, ["design"] = design, ["placed"] = CircuitStep.DesignOf(stands.Cnl), ["runs"] = runs };
            if (stands.Changed is { } edited) { set["edited"] = edited; messages.Add(Designer.Msg("info", $"Average performance run on {stands.Cell}, {edited}.")); }
            sets.Add(set);
        }
        if (sets.Count == 0) return null;
        messages.Add(Designer.Msg("info", $"Average performance: {string.Join("; ", ((JsonArray)sets[0]!["runs"]!).Select(r => $"{Mhz((double)r!["f"]!)} MHz {F((double)r["de"]!, "0.0")} %"))} at {F(spec.Dpd.PoutDbm, "0.0")} dBm{(on is null ? "" : $" on the {on.Named}")}."));
        var made = new JsonObject { ["channel"] = spec.Dpd.Carrier.ChannelMHz, ["pout"] = spec.Dpd.PoutDbm, ["crest"] = spec.Dpd.CfrDb, ["ms"] = ms, ["on"] = on is null ? EmStep.OnEquations : EmStep.On3dEm, ["sets"] = sets };
        if (on is not null) (made["solves"], made["wires"]) = (on.Key, on.Wires);
        return new JsonObject { [on is null ? "average" : "averageEm"] = made };
    }

    /// <summary>A modulated bench at one frequency with every supply current probed, its power within 0.1 dB of the one asked: designs, and runs with and without a correction,
    /// are compared at one power.</summary>
    internal static (string Cnl, bool Driver) At(string bench, double f)
    {
        string cnl = System.Text.RegularExpressions.Regex.Replace(BasebandBench.Probed(bench), @"(?m)^RFfreq=.*$", $"RFfreq={F(f, "R")}");
        bool driver = System.Text.RegularExpressions.Regex.IsMatch(cnl, $@"(?m)^\s*IProbe:{Driver} ");
        if (driver) cnl = System.Text.RegularExpressions.Regex.Replace(cnl, "Baseband=\"([^\"]*)\"", $"Baseband=\"$1,{Driver}\"");
        cnl = System.Text.RegularExpressions.Regex.Replace(cnl, @"(?m)^analysis DPD1 .*$", m => System.Text.RegularExpressions.Regex.Replace(m.Value, @" PoutTol=\S+", "") + " PoutTol=0.1");
        return (cnl, driver);
    }

    private static JsonObject? One(JsonNode? id, Inputs inp, PlacedCell bench, double f, JsonArray messages)
    {
        var (cnl, driver) = At(bench.Cnl, f);
        string stem = $"{bench.Name}_average_{Mhz(f)}";
        File.WriteAllText(Path.Combine(Designer.Staging!, stem + ".cnl"), cnl);
        var call = new JsonObject { ["call"] = "simulate", ["cnl"] = stem + ".cnl", ["analysis"] = "DPD1" };
        if (inp.PcbTech.Length > 0) call["technology"] = inp.PcbTech;
        var reply = Designer.Host!(id, call);
        if ((string?)reply["error"] is { } err) { messages.Add(Designer.Msg("error", $"Average performance at {Mhz(f)} MHz: {err}")); return null; }
        string result = (string)reply["result"]!;
        var npy = new Npy(Path.IsPathRooted(result) ? result : Path.Combine(Designer.Staging!, result));
        double First(string cube) => npy.Has(cube) ? npy.Reals(cube).Values[0] : double.NaN;
        double[] papr = npy.Reals("PAPR_dB").Values, aclr = npy.Reals("ACLR").Values, amps = npy.Has("Idc_A") ? npy.Reals("Idc_A").Values : [];
        double pout = First("Pavg_dBm");
        var one = new JsonObject
        {
            ["f"] = f, ["pout"] = pout, ["gain"] = First("Gt_dB"), ["de"] = First("DE_pct"), ["evm"] = First("EVM_pct"), ["paprIn"] = papr[0], ["paprOut"] = papr[2], ["peak"] = pout + papr[2],
            ["aclrLower"] = aclr[1], ["aclrUpper"] = aclr[2],
        };
        if (amps.Length >= inp.Paths.Count) foreach (var (k, q) in inp.Paths.Index()) one[q.Path.Id] = amps[k];
        if (driver && amps.Length > inp.Paths.Count) one["driver"] = Math.Abs(amps[inp.Paths.Count]);
        // the output power as it was distributed, over its own average, for the power sweep to be averaged over
        var (watts, shape) = npy.Reals("AMAM_Pout_dBm");
        double[] sorted = [.. watts.Take(shape[^1]).Where(double.IsFinite).Select(v => Math.Pow(10, v / 10)).Order()];
        double mean = sorted.Average();
        one["ratio"] = new JsonArray([.. Enumerable.Range(0, Parts).Select(i => (JsonNode)Math.Round(sorted[(int)((i + 0.5) / Parts * sorted.Length)..Math.Max((int)((i + 0.5) / Parts * sorted.Length) + 1, (int)((i + 1.0) / Parts * sorted.Length))].Average() / mean, 5))]);
        // the spectrum against its most, at offsets from the carrier
        var (psd, ps) = npy.Reals("PSD");
        double[] at = npy.Last("PSD");
        int n = ps[^1];
        double most = psd.Take(n).Where(double.IsFinite).Max(), centre = Math.Abs(at[n / 2]) > 1e9 ? f : 0;
        one["offset"] = new JsonArray([.. at.Select(x => (JsonNode)Math.Round((x - centre) / 1e6, 4))]);
        one["spectrum"] = new JsonArray([.. Enumerable.Range(0, n).Select(k => (JsonNode)Math.Round(Math.Max(psd[k] - most, -150), 2))]);
        return one;
    }

    /// <summary>The runs that belong to these cells, on equations or on these solves of them, or none.</summary>
    internal static JsonObject[] Sets(JsonNode? state, string name, bool module, IReadOnlyList<PlacedCell> cells, EmStep.Solves? on = null)
    {
        var kept = state?[on is null ? "average" : "averageEm"];
        if (on is not null && !on.Has((string?)kept?["solves"])) return [];
        var now = Benches(name, module, cells).ToDictionary(b => b.Label, b => CircuitStep.DesignOf(b.Bench.Cnl));
        return [.. (kept?["sets"] as JsonArray ?? []).OfType<JsonObject>().Where(s => now.TryGetValue((string)s["label"]!, out string? d) && d == (string?)s["design"])];
    }

    /// <summary>A run's signal, as the power sweep is averaged over it.</summary>
    internal static SignalDistribution Signal(JsonNode run)
    {
        double[] r = [.. ((JsonArray)run["ratio"]!).Select(v => (double)v!)];
        double mean = r.Average();
        return SignalDistribution.FromHistogram([.. r.Select(v => v / mean)], [.. r.Select(_ => 1.0)], "the run's own output");
    }
}
