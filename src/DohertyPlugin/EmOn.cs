// What stands on the 3D EM result: any bench of the placed design put on its solves, for the report, the DPD and the average; and what the design has
// been through on 3D: how often it was solved and retuned, and its values before the first solve.
using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

internal static partial class EmStep
{
    /// <summary>What a run is said to stand on.</summary>
    public const string On3dEm = "3D EM", OnEquations = "Equations";

    /// <summary>The solves a design stands on, checked against its geometry as it is.</summary>
    /// <param name="All">Puts a bench on every solve; its analyses are left as they are.</param>
    /// <param name="Package">Puts one on the package's solve alone, its board, where it has one, on equations; null where the package is not solved by itself.</param>
    /// <param name="Key">The runs of the solver these are.</param>
    /// <param name="Wires">What was solved for the bond wires, as <see cref="EmSolves.WiresUsed"/> names it; empty where it was not recorded.</param>
    internal sealed record Solves(Func<string, string> All, Func<string, bool, string>? Package, string Key, IReadOnlyList<(EmBlock Block, string File)> Files, string Wires = "")
    {
        /// <summary>The solves for tuning that stand beside these final ones: their runs of the solver, and the blocks solved otherwise.</summary>
        public (string Key, IReadOnlyList<(EmBlock Block, string File)> Files)? Quick { get; init; }
        /// <summary>Whether a run kept with these solver runs is of this design: on these, or on the quick ones beside them.</summary>
        public bool Has(string? key) => key is not null && (key == Key || key == Quick?.Key);
        public string Named => EmStep.Named(Wires);
        /// <summary>What a reader is told of a result that has not been solved with the wires as they are drawn; empty where it was.</summary>
        public string Unconfirmed => Wires switch { "As drawn" => "", "" => "how the bond wires were solved is not recorded", _ => "not confirmed with wires as drawn" };
        /// <summary>What stands with every stability result on wires that are not as drawn: ribbons read the coupling between gate and drain wires low above the band, and a path looks steadier than it is.</summary>
        public string Unsteady => Wires switch { "As drawn" => "", _ when Wires.StartsWith("Ribbon per array", StringComparison.Ordinal) => "Quick solve: stability not confirmed", _ => "Stability not confirmed with wires as drawn" };
    }

    /// <summary>A result on 3D EM is never said without the wires it was solved with.</summary>
    internal static string Named(string? wires) => $"{On3dEm}, wires {(string.IsNullOrEmpty(wires) ? "not recorded" : wires)}";

    /// <summary>What a stored run was simulated on: one that does not say was on equations.</summary>
    internal static string RanOn(JsonNode? run) => (string?)run?["on"] == On3dEm ? Named((string?)run!["wires"]) : OnEquations;

    [GeneratedRegex(@"\d{8}T\d{6}Z-\w+")] private static partial Regex Run();

    /// <summary>The solves of the design as it stands, or in a few words what to press for them.</summary>
    /// <param name="cells">A packaged design's cells; a module's are made here.</param>
    internal static (Solves? On, string? Why) Ready(Inputs inp, Phase4 p4, PlaceSpec place, IReadOnlyList<PlacedCell>? cells, JsonNode? state)
    {
        string name = CircuitStep.Name(inp);
        bool module = ModuleStep.On(inp);
        var blocks = Blocks(inp, name);
        if (state?["em3d"]?["blocks"] is not JsonObject had || blocks.Any(b => had[b.Part] is null && state["em3d"]!["drawn"]?[b.Part] is null)) return (null, "Not solved in 3D: press Run 3D EM.");
        if (module) cells = ModuleCells(inp, p4, place);
        if (cells is null || Folder(state) is null || blocks.Any(b => !AsPlaced(cells, name, state, b))) return (null, "The geometry has changed: press Place, then Run 3D EM.");
        if (Solved(inp, state, f => Path.GetFullPath(f, Designer.Workspace!).Replace('\\', '/')) is not { } files) return (null, "The 3D EM result is out of date: press Run 3D EM.");
        // a final solve stands beside the quick one it was tuned on
        (string, IReadOnlyList<(EmBlock, string)>)? quick = IsFinal(inp, state) && Wires(inp) != "Round" && Quick(inp, state, f => Path.GetFullPath(f, Designer.Workspace!).Replace('\\', '/')) is { } tuning
            ? (Stamps(blocks.Select(b => tuning[b.Part].File)), [.. blocks.Where(HasWires).Select(b => (b, tuning[b.Part].File))]) : null;
        string product = name + "_pkg", board = name + "_board";
        Func<string, string> all;
        Func<string, bool, string>? package = null;
        if (module) all = cnl => OnModule(inp, cells, cnl, files["module"]);
        else
        {
            var plates = Plates(inp, cells);
            var (plan, sheets) = On3d(inp, cells);
            all = cnl => EmBlocks.On(cnl, product, board, files, plates, plan, sheets);
            if (files.TryGetValue("package", out var alone))
                package = (cnl, onBoard) => EmBlocks.On(cnl, product, onBoard ? board : null, new Dictionary<string, (string, IReadOnlyList<string>)> { ["package"] = alone }, plates, plan, sheets);
        }
        return (new(all, package, Stamps(blocks.Select(b => files[b.Part].File)), [.. blocks.Select(b => (b, files[b.Part].File))], blocks.Where(HasWires).Select(b => EmSolves.WiresUsed(files[b.Part].File)).FirstOrDefault() ?? "") { Quick = quick }, null);
    }

    private static string Stamps(IEnumerable<string> files) => string.Join('|', files.Select(f => Run().Match(Stamp(f)) is { Success: true } m ? m.Value : File.GetLastWriteTimeUtc(f).ToString("yyyyMMddTHHmmssZ", CultureInfo.InvariantCulture)));

    // ── what the design has been through on 3D ──────────────────────────────────

    /// <summary>Peak power, dBm, and efficiency, %, and gain, dB, at the average power, each its worst inside the band, of the <paramref name="k"/>th run kept by Run 3D EM:
    /// 0 on equations, 1 on 3D. A module's are its final stage's.</summary>
    internal static double[]? Worst(JsonNode? em, int k)
    {
        if ((em?["finals"] ?? em?["runs"]) is not JsonArray { Count: 2 } runs || runs[k] is not JsonObject one || em!["average"] is null) return null;
        double[] bf = Doubles(em["bench"]), fs = Doubles(em["f"]), pout = Doubles(one["pout"]), eff = Doubles(one["eff"]), gain = Doubles(one["gain"]);
        int n = (int)one["drives"]!;
        double average = 10 * Math.Log10(1e3 * (double)em["average"]!);
        int[] inside = [.. Enumerable.Range(0, bf.Length).Where(i => bf[i] >= fs[0] * (1 - 1e-9) && bf[i] <= fs[^1] * (1 + 1e-9))];
        if (inside.Length == 0 || pout.Length < bf.Length * n) return null;
        double At1(double[] v, int i) => At(pout[(i * n)..((i + 1) * n)], v[(i * n)..((i + 1) * n)], average);
        return [Math.Round(inside.Min(i => pout[(i * n)..((i + 1) * n)].Max()), 2), Math.Round(inside.Min(i => At1(eff, i)), 2), Math.Round(inside.Min(i => At1(gain, i)), 2)];
    }

    /// <summary>Notes a solve or a retune on 3D in the state's <c>emlog</c>; one designed anew on equations starts without one.</summary>
    internal static void Note(string action, Inputs inp, Heavy h, JsonNode? id, JsonNode? was, JsonObject now)
    {
        if (action is "board" or "tune" or "module") { now.Remove("emlog"); return; }
        if (action is not ("runEm" or "finalEm" or "rematch")) return;
        var log = now["emlog"] as JsonObject;
        if (log is null)
        {
            log = new JsonObject { ["began"] = !Retuned(was) && was?["em3d"] is null, ["rounds"] = new JsonArray() };
            if (!Retuned(was)) log["before"] = Values(inp, h, id, was);
            now["emlog"] = log;
        }
        string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var rounds = (JsonArray)log["rounds"]!;
        if (action == "rematch") { rounds.Add(new JsonObject { ["what"] = "rematch", ["on"] = today }); return; }
        if (now["em3d"] is not JsonObject em || Worst(em, 0) is not { } circuit || Worst(em, 1) is not { } solved) return;
        // the solves of this round: a final one in place of the quick one of the same block, the block with the wires first
        var made = (em["blocks"] as JsonObject ?? []).ToDictionary(b => b.Key, b => (string?)b.Value?["file"]);
        if ((bool?)em["final"] == true) foreach (var (k, v) in em["drawn"] as JsonObject ?? []) made[k] = (string?)v?["file"];
        string[] files = [.. made.OrderByDescending(b => b.Key is "package" or "whole" or "module").Where(b => b.Value is not null).Select(b => Path.Combine(Designer.Workspace!, b.Value!)).Where(File.Exists)];
        string key = string.Join('|', files.Select(f => Stamps([f])).Order(StringComparer.Ordinal));
        var one = new JsonObject { ["what"] = "solve", ["on"] = today, ["key"] = key, ["wires"] = files.Length > 0 ? EmSolves.WiresUsed(files[0]) : "", ["circuit"] = Flat(circuit), ["em"] = Flat(solved) };
        // the same solves simulated again are not another round
        if (rounds.LastOrDefault() is JsonObject last && (string?)last["what"] == "solve" && (string?)last["key"] == key) rounds.RemoveAt(rounds.Count - 1);
        rounds.Add(one);
    }

    /// <summary>Its board, or a module's parts, was last tuned on a solve.</summary>
    internal static bool Retuned(JsonNode? state) => (string?)state?["board"]?["model"]?["from"] is { } from && from.StartsWith(On3dEm, StringComparison.Ordinal)
        || state?["module"]?["goals"] is JsonArray || (state?["emlog"]?["rounds"] as JsonArray ?? []).Any(r => (string?)r?["what"] == "rematch");

    /// <summary>The values a retune moves, by the names a reader knows them by: gate voltages, wire loops, chips and lines.</summary>
    internal static JsonObject? Values(Inputs inp, Heavy h, JsonNode? id, JsonNode? state)
    {
        try
        {
            var p4 = Networks.Compute(inp, h, state);
            var q = InputStep.Compute(inp, p4, state);
            var spec = CircuitStep.Spec(inp, p4, q);
            var o = new JsonObject { ["Main VGS"] = F(inp.MainVgs, "0.00") + " V", ["Peaking VGS"] = F(inp.PeakVgs, "0.00") + " V" };
            if (ModuleStep.On(inp))
            {
                var own = ModuleStep.Spec(inp, spec);
                o["Driver VGS"] = F(own.Driver.Vgs, "0.00") + " V";
                foreach (string[] r in ModuleStep.Parts(inp, own)) o[r[1].Length > 0 ? $"{r[0]}, {r[1]}" : r[0]] = r[2];
                return o;
            }
            if (Networks.PackagedPlan(inp, h, id) is not { } plan) return null;
            var s = Networks.Packaged(inp, p4, state, plan, spec);
            foreach (var w in inp.Wires.Where(w => w.Count > 0)) o[$"Wires, {w.Array}"] = $"{w.Count}, loop {F(1e3 * s.Loops.GetValueOrDefault(w.Array, s.Loop), "0.00")} mm";
            foreach (var c in PackagedPlacement.Cells(s).Where(c => c.Name == CircuitStep.Name(inp) + "_board")) foreach (var (k, v) in Lines(EmBlocks.Own(c.Cnl, c.Name))) o[k] = v;
            return o;
        }
        catch (ArgumentException) { return null; }
    }

    [GeneratedRegex(@"^\s*(SRLC|MLIN|C|R|L):(\S+) (.*)$")] private static partial Regex Part();
    [GeneratedRegex(@"(?<![\w])([RLCW])=(\S+)( mm)?")] private static partial Regex Given();

    /// <summary>A board cell's chips and lines, as they are read.</summary>
    internal static IEnumerable<(string Name, string Value)> Lines(string cell)
    {
        foreach (string l in cell.Split('\n'))
        {
            if (Part().Match(l) is not { Success: true } m) continue;
            var v = Given().Matches(m.Groups[3].Value).GroupBy(g => g.Groups[1].Value).ToDictionary(g => g.Key, g => (Text: g.First().Groups[2].Value, Mm: g.First().Groups[3].Success));
            double Of(string k, double unit) => v.TryGetValue(k, out var x) && double.TryParse(x.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) ? d * (x.Mm ? 1e-3 : 1) / unit : double.NaN;
            string value = m.Groups[1].Value == "MLIN" ? $"{F(Of("W", 1e-3), "0.00")} × {F(Of("L", 1e-3), "0.00")} mm"
                : Of("C", 1e-12) is var c && double.IsFinite(c) && c > 0 ? $"{F(c, "0.0#")} pF" : m.Groups[1].Value == "L" ? $"{F(Of("L", 1e-9), "0.0#")} nH" : $"{F(Of("R", 1), "0.##")} Ω";
            if (!value.Contains('—')) yield return (m.Groups[2].Value, value);
        }
    }
}
