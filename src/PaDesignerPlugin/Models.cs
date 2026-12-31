using System.Globalization;
using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace CircuitRF.PaDesign.Plugin;

/// <summary>A composed model file as the tool reads it (§7.3): its base periphery and its network's size rules. Only the
/// numbers the scaling needs; circuitRF itself reads the model when a bench runs.</summary>
internal sealed record ModelInfo(string Path, string Name, int BaseFingers, double UnitWidthUm, Dictionary<string, string> Rules, Dictionary<string, double> Values, string Sha, double MostC)
{
    public static ModelInfo Read(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        var entry = zip.GetEntry("model.json") ?? throw new FormatException($"{System.IO.Path.GetFileName(path)} is not a composed model.");
        using var s = entry.Open();
        var m = JsonNode.Parse(s)!.AsObject();
        int n = (int?)m["BasePeriphery"]?["Fingers"] ?? throw new FormatException("The model states no base finger count.");
        double w = Width((string?)m["BasePeriphery"]?["UnitWidth"] ?? "");
        var rules = new Dictionary<string, string>();
        if (m["Network"]?["Scaling"] is JsonObject sc) foreach (var (k, v) in sc) rules[k] = (string?)v ?? "fixed";
        // The network's parameter values, from its "parameters" line (Name=value unit).
        var values = new Dictionary<string, double>();
        string net = (string?)m["Network"]?["Netlist"] ?? "";
        foreach (var line in net.Split('\n').Where(l => l.TrimStart().StartsWith("parameters", StringComparison.Ordinal)))
            foreach (System.Text.RegularExpressions.Match t in System.Text.RegularExpressions.Regex.Matches(line, @"(\w+)=([-+0-9.eE]+)"))
                if (double.TryParse(t.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) values[t.Groups[1].Value] = v;
        using var f = File.OpenRead(path);
        return new ModelInfo(path, System.IO.Path.GetFileName(path), n, w, rules, values, Convert.ToHexString(SHA256.HashData(f))[..16],
            (string?)m["Temperature"]?["Mode"] == "Range" && (double?)m["Temperature"]!["Tmax"] is { } most ? most : double.PositiveInfinity);
    }

    private static double Width(string text)
    {
        var t = text.Trim().Replace("µ", "u", StringComparison.Ordinal);
        double k = t.EndsWith("mm", StringComparison.Ordinal) ? 1000 : t.EndsWith("um", StringComparison.Ordinal) ? 1 : t.EndsWith('m') ? 1e6 : 1e6;
        string num = new([.. t.TakeWhile(c => char.IsDigit(c) || c is '.' or 'e' or 'E' or '-' or '+')]);
        return double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 0
            ? v * k : throw new FormatException($"The model's unit width '{text}' is not a length.");
    }

    /// <summary>Lead inductances and their mutuals: the elements that fall as the fingers rise (perFingerInverse, L or M).</summary>
    public IEnumerable<string> Leads => Rules.Where(r => r.Value == "perFingerInverse" && (r.Key.StartsWith('L') || r.Key.StartsWith('M'))).Select(r => r.Key);
    /// <summary>Pad capacitances: the elements that grow with the fingers (perFinger, C).</summary>
    public IEnumerable<string> Pads => Rules.Where(r => r.Value == "perFinger" && r.Key.StartsWith('C')).Select(r => r.Key);

    /// <summary>Writes the tool's own copy (§7.3) with the leads and pads kept as the model has them ("scale with fingers"),
    /// held at their base values ("fixed"), or taken out ("leave out": inductances and pad capacitances set to zero, for a
    /// wire array or EM segment that already holds them).</summary>
    public void CopyTo(string dest, string leads)
    {
        using var zin = ZipFile.OpenRead(Path);
        using var fs = File.Create(dest);
        using var zout = new ZipArchive(fs, ZipArchiveMode.Create);
        foreach (var e in zin.Entries)
        {
            var o = zout.CreateEntry(e.FullName, CompressionLevel.Optimal);
            using var w = o.Open();
            using var r = e.Open();
            if (e.FullName != "model.json" || leads == "scale with fingers") { r.CopyTo(w); continue; }
            var m = JsonNode.Parse(r)!.AsObject();
            var sc = m["Network"]!["Scaling"]!.AsObject();
            var names = Leads.Concat(Pads).ToList();
            foreach (var k in names) sc[k] = "fixed";
            if (leads == "leave out" && m["Network"]!["Netlist"] is JsonValue nv)
            {
                string net = (string)nv!;
                foreach (var k in names)
                    net = System.Text.RegularExpressions.Regex.Replace(net, $@"(?<=\s){k}=\S+", $"{k}=0");
                m["Network"]!["Netlist"] = net;
            }
            using var sw = new StreamWriter(w);
            sw.Write(m.ToJsonString());
        }
    }
}

/// <summary>Runs §7.3's extraction through the simulate host call and fits the laws in the library. Runs on a button only.</summary>
internal static class Extract
{
    public sealed record Plan(string Name, ModelRef Model, double Vgs, double Ropt, double BackoffRatio, double HighSwing, int Points, int Loads);

    /// <summary>One device's laws: <paramref name="p"/>'s gate-driven sweeps into its loads and the drain-driven off-state
    /// sweep, each a bench written to the staging folder and run by circuitRF.</summary>
    public static Level2Laws Run(Plan p, double f, double vdd, Func<string, string, IReadOnlyList<SweepPoint>> simulate)
    {
        // From a little below Ropt to the back-off load (DOH-6 gate: starting at 0.7·Ropt, the main near peak, whose
        // load falls below Ropt as the peaking device pulls it, met 3° where starting at Ropt missed by 5.5°), and one
        // more at twice the back-off load: there the drain is held at the knee from small drive on, so the table reaches
        // the largest swing the device can make. Off centre the main sees more than the back-off load and asks for it.
        var loads = p.Loads > 1
            ? [.. Benches.Loads(0.7 * p.Ropt, p.BackoffRatio / 0.7, p.Loads), 2 * p.BackoffRatio * p.Ropt]
            : Benches.Loads(p.Ropt, p.BackoffRatio, 1);
        // The drain-driven bench first: its smallest swing gives the drain's own capacitance, which each load bench then
        // resonates so the loads are the ones the current generator sees, as in the design.
        var dd = simulate($"{p.Name}-drain", Benches.DrainDriven(p.Model, f, vdd, p.Vgs, 0.5, 0.92 * vdd, p.Points));
        double cout = dd.Count > 0 && dd[0].Vd.Magnitude > 0 ? Math.Max(0, (dd[0].Id / dd[0].Vd).Imaginary / (2 * Math.PI * f)) : 0;
        var sweeps = new List<LoadSweep>();
        for (int i = 0; i < loads.Length; i++)
            sweeps.Add(new LoadSweep(loads[i], simulate($"{p.Name}-load{i + 1}", Benches.Sweep(p.Model, f, vdd, p.Vgs, loads[i], 0.2, p.HighSwing, p.Points, cout))));
        return Extraction.Fit(sweeps, f, p.Model.WidthMm, vdd, p.Vgs, System.IO.Path.GetFileName(p.Model.File), drainDriven: dd,
            smallSignal: loads.Length >= 2 ? null : (dd[0].Ig / dd[0].Vd / p.Model.WidthMm, dd[0].Id / dd[0].Vd / p.Model.WidthMm), absorbedF: cout);
    }

    /// <summary>The sweep points of a staged result: V("g",1), V("d",1), I("Ig",1), the current into the drain −I("Id",1)
    /// and its DC.</summary>
    public static List<SweepPoint> Points(Npy r)
    {
        var list = new List<SweepPoint>();
        for (int i = 0; i < r.Points("V"); i++)
            list.Add(new SweepPoint(r.At("V", i, "g", 1), r.At("V", i, "d", 1), r.At("I", i, "Ig", 1), -r.At("I", i, "Id", 1), -r.At("I", i, "Id", 0).Real));
        return list;
    }
}

/// <summary>Level-2 laws to and from the document's state, so an extraction survives a save and is not repeated.</summary>
internal static class LawsJson
{
    private static JsonArray C(IEnumerable<Complex> z) => new([.. z.Select(c => (JsonNode)new JsonArray(c.Real, c.Imaginary))]);
    private static JsonArray D(IEnumerable<double> v) => new([.. v.Select(x => (JsonNode)x)]);
    private static Complex[] Cx(JsonNode? n) => [.. (n as JsonArray ?? []).Select(e => new Complex((double)e![0]!, (double)e[1]!))];
    private static double[] Dx(JsonNode? n) => [.. (n as JsonArray ?? []).Select(e => (double)e!)];

    public static JsonObject Write(Level2Laws l) => new()
    {
        ["source"] = l.Source, ["plane"] = l.Plane, ["f"] = l.Frequency, ["vdd"] = l.Vdd, ["vgs"] = l.GateBias, ["mm"] = l.WidthMm,
        ["loads"] = C(l.Loads), ["swing"] = D(l.Swing),
        ["vd"] = new JsonArray([.. l.DrainSwing.Select(r => (JsonNode)D(r))]),
        ["g21"] = new JsonArray([.. l.G21.Select(r => (JsonNode)C(r))]),
        ["g11"] = new JsonArray([.. l.G11.Select(r => (JsonNode)C(r))]),
        ["dc"] = new JsonArray([.. l.Dc.Select(r => (JsonNode)D(r))]),
        ["y12"] = C([l.Y12]), ["y22"] = C([l.Y22]),
        ["dd"] = D(l.DrainDriven), ["y12d"] = C(l.Y12Driven), ["y22d"] = C(l.Y22Driven), ["absorbed"] = l.AbsorbedF,
    };

    public static Level2Laws Read(JsonObject o) => new()
    {
        Source = (string?)o["source"] ?? "", Plane = (string?)o["plane"] ?? "pins", Frequency = (double)o["f"]!, Vdd = (double)o["vdd"]!,
        GateBias = (double)o["vgs"]!, WidthMm = (double)o["mm"]!, Loads = Cx(o["loads"]), Swing = Dx(o["swing"]),
        DrainSwing = [.. o["vd"]!.AsArray().Select(Dx)], G21 = [.. o["g21"]!.AsArray().Select(Cx)],
        G11 = [.. o["g11"]!.AsArray().Select(Cx)], Dc = [.. o["dc"]!.AsArray().Select(Dx)],
        Y12 = Cx(o["y12"])[0], Y22 = Cx(o["y22"])[0], DrainDriven = Dx(o["dd"]), Y12Driven = Cx(o["y12d"]), Y22Driven = Cx(o["y22d"]),
        AbsorbedF = (double?)o["absorbed"] ?? 0,
    };
}
