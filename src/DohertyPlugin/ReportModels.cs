using System.IO.Compression;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

/// <summary>What the report says of the models it stands on, and the temperatures it draws on the wires and the board.</summary>
internal static class ReportModels
{
    public const string Wires = "WireTempAlong", Traces = "TraceTempAlong";

    private static string F(double v, string fmt) => v.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A transistor model as its own file states it: what kind it is, and the traps it holds with their time constants.</summary>
    public sealed record Transistor(string Name, string Kind, string Traps, bool HasTraps, bool HasHeat)
    {
        public static Transistor Read(string path)
        {
            using var zip = ZipFile.OpenRead(path);
            using var stream = (zip.GetEntry("model.json") ?? throw new FormatException("no model.json")).Open();
            var m = JsonNode.Parse(stream)!.AsObject();
            var methods = (m["Core"]?["Constituents"] as JsonObject ?? []).Select(c => (string?)c.Value?["Method"]).OfType<string>().Distinct().ToArray();
            string core = methods is ["ANN"] ? "Fitted neural-network" : methods.Length > 0 ? $"Fitted {string.Join(" and ", methods)}" : "Fitted";
            var states = m["Traps"] is JsonObject t && (string?)t["Model"] is not (null or "None") ? (t["States"] as JsonArray ?? []).Select(s => (string?)s).ToArray() : [];
            string Tau(string key) => (double?)m["Traps"]?["Parameters"]?[key] is { } s ? s >= 1e-3 ? $"{F(s * 1e3, "0.##")} ms" : s >= 1e-6 ? $"{F(s * 1e6, "0.##")} µs" : $"{F(s * 1e9, "0.##")} ns" : "?";
            string traps = string.Join("; ", states.Select(s => s switch
            {
                "phi1" => $"gate lag, capture {Tau("TauCapt1")}, release {Tau("TauEmit1")}", "phi2" => $"drain lag, capture {Tau("TauCapt2")}, release {Tau("TauEmit2")}", _ => s,
            }));
            return new Transistor(Path.GetFileName(path), $"{core} FET, currents and charges, in an extracted parasitic network",
                states.Length > 0 ? traps + (!states.Contains("phi1") ? "; no gate lag" : !states.Contains("phi2") ? "; no drain lag" : "") : "none in the model", states.Length > 0, m["Thermal"] is JsonObject);
        }
    }

    /// <summary>Whether the placed transistors leave a switch of their model on: every one's line is read, as the runs read it.</summary>
    public static bool On(IEnumerable<PlacedCell> cells, string name) => !cells.SelectMany(c => c.Cnl.Split('\n')).Where(l => l.TrimStart().StartsWith("ComposedFET:", StringComparison.Ordinal))
        .Any(l => System.Text.RegularExpressions.Regex.IsMatch(l, $@"\b{name}=(no|off|false|0)\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase));

    /// <summary>Each place's temperature over the signal at the frequency whose hottest place is hottest, by the wire's or line's name.</summary>
    public sealed record Along(double F, string[] Names, double[][] C)
    {
        public double Max => C.SelectMany(c => c).Max();
        public int Hottest => Array.IndexOf(C, C.MaxBy(c => c.Max())!);
    }

    /// <summary>The profiles in <paramref name="cube"/>, [frequency, drive, name, place], each place averaged over the signal's envelope as the tables are.</summary>
    public static Along? Profiles(Npy npy, string cube, double[] fs, double[][] pout, double cold, double average, SignalDistribution signal, Func<string, string> name)
    {
        if (!npy.Has(cube)) return null;
        var (v, shape) = npy.Reals(cube);
        string[] names = [.. npy.Rows(cube).Select(name)];
        int nd = shape[^3], n = shape[^2], np = shape[^1];
        Along? best = null;
        for (int fi = 0; fi < fs.Length; fi++)
        {
            var c = Enumerable.Range(0, n).Select(i => Enumerable.Range(0, np).Select(k =>
                TuneStep.OverSignal(pout[fi], [.. Enumerable.Range(0, nd).Select(d => v[((fi * nd + d) * n + i) * np + k])], cold, average, signal)).ToArray()).ToArray();
            var at = new Along(fs[fi], names, c);
            if (best is null || at.Max > best.Max) best = at;
        }
        return best;
    }

    /// <summary>The file a heat picture reads (<c>render --heat</c>).</summary>
    public static string Write(string file, string title, string kind, Along a)
    {
        var of = new JsonObject();
        for (int i = 0; i < a.Names.Length; i++) of[a.Names[i]] = new JsonArray([.. a.C[i].Select(t => (JsonNode)Math.Round(t, 2))]);
        var all = a.C.SelectMany(c => c).ToArray();
        string path = Path.Combine(Designer.Staging!, file);
        File.WriteAllText(path, new JsonObject { ["title"] = title, ["min"] = Math.Floor(all.Min()), ["max"] = Math.Ceiling(all.Max()), [kind] = of }.ToJsonString());
        return path;
    }
}
