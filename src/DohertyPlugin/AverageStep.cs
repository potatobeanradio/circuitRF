// What the amplifier does on average with a modulated signal: one circuit-envelope run at each frequency with the chosen carrier, its crest reduced, at the
// average output power, and nothing correcting it. The DPD analysis with no iterations does just that: it reduces the crest, finds the drive that gives the
// power and runs the envelope once. Kept in the state as average, for the report's slide.
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

internal static class AverageStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);
    private static string Mhz(double f) => F(f / 1e6, "0");
    /// <summary>A module's driver supply, where its bench has a probe on it.</summary>
    private const string Driver = "IDRV";
    /// <summary>The output power's own distribution is kept in this many equal parts.</summary>
    private const int Parts = 200;

    /// <summary>The benches this runs on: the board's, or the module's and its final stage's alone.</summary>
    private static List<(string Label, PlacedCell Bench)> Benches(string name, bool module, IReadOnlyList<PlacedCell> cells)
    {
        var list = new List<(string, PlacedCell)>();
        void Take(string label, string cell) { if (cells.FirstOrDefault(c => c.Name == cell + "_dpd") is { } c) list.Add((label, c)); }
        if (module) { Take("Line-up", DohertyModule.Product(name)); Take("Final stage alone", DohertyModule.Final(name)); }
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

    public static JsonObject? Run(JsonNode? id, Inputs inp, Phase4 p4, Phase4In q, JsonNode? state, JsonArray messages)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Run works inside circuitRF.")); return null; }
        var spec = CircuitStep.Spec(inp, p4, q);
        spec = spec with { Dpd = spec.Dpd! with { Iterations = 0 } };      // no correction at all
        bool module = ModuleStep.On(inp);
        List<(string Label, PlacedCell Bench)> benches;
        try
        {
            benches = Benches(CircuitStep.Name(inp), module, module ? ModuleStep.Cells(inp, spec)
                : spec.Packaged is not null && Networks.PackagedPlan(inp, Designer.HeavyNow!, id) is { } plan ? PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, plan, spec)) : []);
        }
        catch (ArgumentException e) { messages.Add(Designer.Msg("warning", e.Message)); return null; }
        double ms = 1e3 * spec.Dpd.Carrier.RecordS;
        if (inp.AverageOverSymbol) ms = 1e3 * SymbolS;
        if (benches.Count == 0) { messages.Add(Designer.Msg("warning", "Average performance needs the design on its board: Tune and Design board first.")); return null; }
        double mid = (p4.Spec.Low + p4.Spec.High) / 2;
        double[] fs = inp.DpdAt == "Centre" ? [mid] : [p4.Spec.Low, mid, p4.Spec.High];
        var sets = new JsonArray();
        int done = 0;
        foreach (var (label, bench) in benches)
        {
            string design = CircuitStep.DesignOf(bench.Cnl);
            var runs = new JsonArray();
            foreach (double f in fs)
            {
                Designer.Say($"{(label.Length > 0 ? label + ", " : "")}{Mhz(f)} MHz: {done + 1} of {fs.Length * benches.Count}", (double)done++ / (fs.Length * benches.Count));
                if (One(id, inp, inp.AverageOverSymbol ? bench with { Cnl = Short(bench.Cnl) } : bench, f, messages) is not { } one) return null;
                runs.Add(one);
            }
            sets.Add(new JsonObject { ["label"] = label, ["design"] = design, ["runs"] = runs });
        }
        messages.Add(Designer.Msg("info", $"Average performance: {string.Join("; ", ((JsonArray)sets[0]!["runs"]!).Select(r => $"{Mhz((double)r!["f"]!)} MHz {F((double)r["de"]!, "0.0")} %"))} at {F(spec.Dpd.PoutDbm, "0.0")} dBm."));
        return new JsonObject { ["average"] = new JsonObject { ["channel"] = spec.Dpd.Carrier.ChannelMHz, ["pout"] = spec.Dpd.PoutDbm, ["crest"] = spec.Dpd.CfrDb, ["ms"] = ms, ["sets"] = sets } };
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
        if (amps.Length >= 2) { one["main"] = amps[0]; one["peaking"] = amps[1]; }
        if (driver && amps.Length >= 3) one["driver"] = Math.Abs(amps[2]);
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

    /// <summary>The runs that belong to these cells, or none.</summary>
    internal static JsonObject[] Sets(JsonNode? state, string name, bool module, IReadOnlyList<PlacedCell> cells)
    {
        var now = Benches(name, module, cells).ToDictionary(b => b.Label, b => CircuitStep.DesignOf(b.Bench.Cnl));
        return [.. (state?["average"]?["sets"] as JsonArray ?? []).OfType<JsonObject>().Where(s => now.TryGetValue((string)s["label"]!, out string? d) && d == (string?)s["design"])];
    }

    /// <summary>A run's signal, as the power sweep is averaged over it.</summary>
    internal static SignalDistribution Signal(JsonNode run)
    {
        double[] r = [.. ((JsonArray)run["ratio"]!).Select(v => (double)v!)];
        double mean = r.Average();
        return SignalDistribution.FromHistogram([.. r.Select(v => v / mean)], [.. r.Select(_ => 1.0)], "the run's own output");
    }
}
