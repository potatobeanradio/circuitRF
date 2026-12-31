// The 3D EM step of a module: its laminate and bond wires solved whole, from the first ground up, with a port at every chip part, die pad and pin,
// and the line-up and the final stage alone simulated on it beside their line models.
using System.Text.Json.Nodes;

namespace CircuitRF.Doherty.Plugin;

internal static partial class EmStep
{
    private static EmBlock ModuleBlock(string name) => new("module", DohertyModule.EmCell(name), "Module");

    /// <summary>The elements at metal with Mesh at 3 GHz, m; the run solves at 1.6 times that first and takes both to none.</summary>
    private const double ModuleEdge = 0.25e-3;

    /// <summary>The laminate as the solve has it.</summary>
    private static ModuleSlab Slab(JsonObject tech)
    {
        var stack = (tech["stackup"] as JsonArray ?? []).OfType<JsonObject>().Where(l => (string?)l["kind"] != "via").ToList();
        List<int> metal = [.. Enumerable.Range(0, stack.Count).Where(i => (string?)stack[i]["kind"] == "conductor")];
        double T(JsonObject l) => (double?)l["thickness"] ?? 0;
        (double H, double Er, double Tan) Between(int a, int b)
        {
            var all = stack.Take(b).Skip(a + 1).ToList();
            var slabs = all.Where(l => (string?)l["kind"] == "dielectric" && T(l) > 0).ToList();
            double h = slabs.Sum(T);
            return (all.Sum(T), slabs.Sum(l => T(l) * ((double?)l["er"] ?? 1)) / h, slabs.Sum(l => T(l) * ((double?)l["tanD"] ?? 0)) / h);
        }
        var (h, er, tan) = Between(metal[0], metal[1]);
        var (fill, fillEr, fillTan) = Between(metal[1], metal[^2]);
        return new(T(stack[metal[0]]), h, er, tan, T(stack[metal[1]]), fill, fillEr, fillTan, T(stack[metal[^2]]), (double?)stack[metal[0]]["sigma"] ?? 5.8e7);
    }

    /// <summary>The module's cells with the ones that are solved, their technologies written into <paramref name="staging"/> when it is given.</summary>
    internal static IReadOnlyList<PlacedCell> ModuleCells(Inputs inp, Phase4 p4, PlaceSpec place, string? staging = null)
    {
        var spec = ModuleStep.Spec(inp, place, null, staging);
        var slab = Slab(inp.PcbTechnology!);
        double er = DieTechnology.Er(inp);
        if (staging is not null)
        {
            File.WriteAllText(Path.Combine(staging, ModuleTech), DohertyModule.EmTechnology(spec.Board, slab));
            File.WriteAllText(Path.Combine(staging, ModuleDieTech), DohertyModule.EmDieTechnology(spec.Layers, spec.DieTop, er, 0.0002));
        }
        return [.. DohertyModule.Cells(spec), .. ShieldStep.OverModule(inp, p4, DohertyModule.EmCells(spec, slab, er, Harmonics(p4) * p4.Spec.High, ModuleEdge * 3e9 / inp.EmMesh, EmStep.Wires(inp)))];
    }

    internal const string ModuleTech = "module-em.ctech", ModuleDieTech = "module-em-die.ctech";

    /// <summary>What of the solved module is geometry, as one key.</summary>
    internal static JsonObject DrawnModule(IReadOnlyList<PlacedCell> cells, string name)
    {
        string own = DohertyModule.EmCell(name);
        return new() { [own] = CircuitStep.DesignOf(string.Concat(cells.Where(c => c.Name.StartsWith(own, StringComparison.Ordinal)).Select(c => DieTemperatures.Without(c.Cnl) + c.Derive + string.Concat(c.Files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Value))))) };
    }

    private static string OnModule(Inputs inp, IReadOnlyList<PlacedCell> cells, string cnl, (string File, IReadOnlyList<string> Ports) solved)
        => DohertyModule.OnEm(cnl, CircuitStep.Name(inp), solved.File, solved.Ports, Plates(inp, cells), Slab(inp.PcbTechnology!).Height);

    /// <summary>What puts a bench of the module on its solve; null when the module as it is placed is not solved.</summary>
    internal static Func<string, string>? OnSolved(Inputs inp, Phase4 p4, PlaceSpec place, JsonNode? state)
    {
        var cells = ModuleCells(inp, p4, place);
        return AsPlaced(cells, CircuitStep.Name(inp), state, ModuleBlock(CircuitStep.Name(inp))) && Solved(inp, state, f => Path.GetFullPath(f, Designer.Workspace!).Replace('\\', '/')) is { } files
            ? cnl => OnModule(inp, cells, cnl, files["module"]) : null;
    }

    /// <summary>The cells Place adds once the module as it stands is solved: it and its final alone on the 3D result, with their benches.</summary>
    internal static IReadOnlyList<PlacedCell> PlacedModule(Inputs inp, Phase4 p4, IReadOnlyList<PlacedCell> cells, JsonNode? state)
    {
        string name = CircuitStep.Name(inp);
        if (Blocks(inp, name).Any(b => !AsPlaced(cells, name, state, b)) || Solved(inp, state, f => f) is not { } files) return [];
        return [.. DohertyModule.OnEmCells(name, cells, cnl => OnModule(inp, cells, cnl, files["module"]))
            .Select(c => c with { Cnl = Harmonic().Replace(c.Cnl, m => c.Role == "dpd" ? m.Value : $"MaxHarm={Harmonics(p4)}") })];
    }

    private static JsonObject? ActModule(Inputs inp, Phase4 p4, JsonNode? id, JsonNode? state, JsonArray messages, bool final)
    {
        JsonObject? No(string why) { messages.Add(Designer.Msg("error", why)); return null; }
        string name = CircuitStep.Name(inp), bench = DohertyModule.Product(name) + "_driveup", alone = DohertyModule.Final(name) + "_driveup";
        var place = CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, state));
        var cells = ModuleCells(inp, p4, place);
        var block = ModuleBlock(name);
        if (Folder(state) is not { } folder || !File.Exists(Path.Combine(folder, ViewOf(block)))) return No("Place the design first.");
        if (!AsPlaced(cells, name, state, block)) return No("Place the design again: the module is not as designed.");

        var em = state?["em3d"] is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
        var had = em["blocks"] as JsonObject ?? new JsonObject();
        em["blocks"] = had;
        const double Solves = 0.5;
        if (!Ready(id, folder, name, [block], messages)) return null;
        if (!SolveAll(inp, id, folder, name, [block], em, final, Solves, messages)) return had.Count > 0 ? new JsonObject { ["em3d"] = em } : null;

        // what is compared is the placed benches, and the solve in its place of lines and wires
        var stand = new Dictionary<string, string>();
        foreach (string cell in new[] { bench, alone })
        {
            var (one, missing) = PlacedBench.Read(id, state, cell, cells.First(c => c.Name == cell).Cnl);
            if (one is null) { messages.Add(Designer.Msg("error", missing!)); return new JsonObject { ["em3d"] = em }; }
            if (one.Changed is { } edited) messages.Add(Designer.Msg("info", $"Compared on {cell}, {edited}."));
            stand[cell] = one.Cnl;
        }
        foreach (string old1 in Compared) em.Remove(old1);
        var now = new JsonObject { ["em3d"] = em.DeepClone(), ["p12"] = state!["p12"]!.DeepClone() };
        var (best, quick) = Both(inp, now);
        string[] on = quick is null ? ["circuit", "em"] : ["circuit", "quick", "em"];
        double lo = p4.Spec.Low, hi = p4.Spec.High;
        double[] fs = [lo, (lo + hi) / 2, hi];
        var pairs = new Dictionary<string, JsonArray> { ["runs"] = [], ["finals"] = [] };
        double from = Solves;
        string whole = "";        // the line-up on the best solve, the last of its runs
        foreach (var (which, cell) in new[] { ("runs", bench), ("finals", alone) })
            foreach (string what in on)
            {
                double to = from + (1 - Solves) / 2 / on.Length, mid = (from + to) / 2;
                Designer.Stage($"{(which == "runs" ? "Line-up" : "Final stage")} on {What(what, quick)}", from, mid);
                string cnl = stand[cell];
                try { if (what != "circuit") cnl = OnModule(inp, cells, cnl, (what == "quick" ? quick! : best)["module"]); }
                catch (ArgumentException e) { messages.Add(Designer.Msg("error", e.Message)); return new JsonObject { ["em3d"] = em }; }
                if (Simulated(inp, p4, id, cnl, $"doherty-em-{which}-{what}", fs, mid, to, messages) is not { } one) return new JsonObject { ["em3d"] = em };
                if (which == "runs") whole = cnl;
                if (what == "quick") { em["quick"] ??= new JsonObject(); em["quick"]![which] = one; } else pairs[which].Add(one);
                from = to;
            }
        foreach (var (which, two) in pairs) em[which] = two;
        em["final"] = IsFinal(inp, now);
        em["design"] = CircuitStep.DesignOf(cells.First(c => c.Name == bench).Cnl);
        ShieldStep.Mark(inp, em);
        ShieldStep.Steady(inp, id, whole, (lo + hi) / 2, em, messages);
        em["f"] = Flat(fs);
        em["bench"] = Flat([.. place.Frequencies]);
        em["average"] = inp.AveragePower;
        messages.Add(Designer.Msg("info", $"Solved. Place again to get {DohertyModule.Product(name)}_em_driveup, the schematic on this result."));
        return new JsonObject { ["em3d"] = em };
    }
}
