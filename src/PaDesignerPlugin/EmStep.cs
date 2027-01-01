// The 3D EM step: the placed board, package and wires solved by the 3D solver the user prefers, and the design simulated again on what it gave,
// beside the same bench on line models. What is solved is kept until its geometry changes, so a new chip value, bias or die costs a circuit run only.
using System.Globalization;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CircuitRF.PaDesign.Plugin;

internal static partial class EmStep
{
    private static string F(double v, string fmt) => double.IsFinite(v) ? v.ToString(fmt, CultureInfo.InvariantCulture) : "—";

    /// <summary>The harmonic of the band's top the sweep ends at, and harmonic balance on it: the fifth, or the last under 11 GHz but the third at least. At
    /// 3.6 GHz the fourth and fifth moved the peak power by 0.06 dB and the efficiency by 0.2 points, and doubled the solves.</summary>
    public static int Harmonics(Phase4 p4) => Math.Clamp((int)(11.1e9 / p4.Spec.High), 3, 5);

    [GeneratedRegex(@"[ \t]+[CLRQ]=\S+([ \t]+[a-zA-Zµ]+(?=[ \t\r\n]|$))?")] private static partial Regex Value();
    [GeneratedRegex(@"^! circuitRF-EM 3D (?:mesh: (?<tets>\d+) tetra|run cost: wall (?<wall>.+?); .*? (?<peak>[\d.]+ GB))")] private static partial Regex Cost();
    [GeneratedRegex(@"\bMaxHarm=\d+")] private static partial Regex Harmonic();

    public static EmPlan Plan(Inputs inp, Phase4 p4)
    {
        var (h, er) = inp.PcbTechnology is null ? (0, 1) : Laminate.Slab(inp.PcbTechnology);
        return new(inp.EmHow == "One solve", Harmonics(p4) * p4.Spec.High, inp.EmMesh, h, er, Wires(inp));
    }

    /// <summary>The picked wire bonds as a setup's BondWires.</summary>
    internal static string Wires(Inputs inp) => inp.EmBond switch { "As drawn" => "Round", "Ribbon per wire" => "Ribbon", _ => "Row" };

    /// <summary>What is solved: a module whole, else the package and its board the way picked.</summary>
    private static IReadOnlyList<EmBlock> Blocks(Inputs inp, string name) => ModuleStep.On(inp) ? [ModuleBlock(name)] : EmBlocks.Blocks(name, inp.EmHow == "One solve", ShieldStep.On(inp));

    /// <summary>What of each solved cell is geometry, as short keys: its lines and lands and where they stand, not the chips' values.</summary>
    public static JsonObject Drawn(IReadOnlyList<PlacedCell> cells, string name)
    {
        var o = new JsonObject();
        foreach (string part in EmBlocks.Blocks(name, true).Concat(EmBlocks.Blocks(name, false)).Append(EmBlocks.Blocks(name, false, true)[1]).Select(b => b.Cell))
            if (cells.FirstOrDefault(c => c.Name == part) is { } c)
                o[part] = CircuitStep.DesignOf(Value().Replace(DieTemperatures.Without(EmBlocks.Own(c.Cnl, part)), "") + ShieldStep.Keyless(c.Derive));
        return o;
    }

    private static IEnumerable<string> Drawings(string folder, EmBlock block, string product)
        => (block.Part == "whole" ? new[] { block.Cell, product } : block.Part == "module" ? (IEnumerable<string>)Directory.EnumerateDirectories(folder, block.Cell + "*").Select(d => Path.GetFileName(d)!).Order(StringComparer.Ordinal) : [block.Cell]).SelectMany(cell => Directory.EnumerateFiles(Path.Combine(folder, cell), "*", SearchOption.AllDirectories)
            .Where(f => Path.GetExtension(f) is ".clay" or ".wBond" or ".cbond" || Path.GetFileName(f) == cell + ".c3d").Order(StringComparer.Ordinal));

    /// <summary>A result of the drawings as they are that no run here has recorded, as when the run was stopped after it; null when there is none.</summary>
    private static string? Left(string folder, EmBlock block, string product, string view = "")
    {
        string results = Path.Combine(Designer.Workspace!, "results");
        if (!Directory.Exists(results)) return null;
        var drawn = StandsOn(folder, block, product).Max(File.GetLastWriteTimeUtc);
        return new DirectoryInfo(results).EnumerateFiles(block.Cell + view + " *.s*p").Where(f => f.LastWriteTimeUtc > drawn).MaxBy(f => f.LastWriteTimeUtc)?.FullName;
    }

    /// <summary>The run a result file is from. Files keep their names from solve to solve, so a saved design opened again after another was solved would otherwise be simulated on the other's.</summary>
    private static string Stamp(string file) => File.ReadLines(file).TakeWhile(l => l.StartsWith('!')).FirstOrDefault(l => l.Contains("EM stamp:", StringComparison.Ordinal)) ?? "";

    internal static bool Own(JsonObject block, string file) => File.Exists(file) && ((string?)block["stamp"] is not { } was || Stamp(file) == was);

    /// <summary>The files a block's 3D view is made of, as one key: a layout or a view edited by hand is another geometry.</summary>
    private static string Key(string folder, EmBlock block, string product) => Both(then =>
    {
        var text = new StringBuilder();
        foreach (string f in Drawings(folder, block, product))
            text.Append(Versions.Plainly(Path.GetFileName(f))).Append(Geometry(f, then));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))[..16] + Deeper(folder, block, product, then);
    });

    private static string? Folder(JsonNode? state) => Designer.Workspace is { } root && state?["p12"] is JsonObject placed ? Path.Combine(root, (string?)placed["folder"] ?? "") : null;

    internal static bool HasWires(EmBlock b) => b.Part is "package" or "whole" or "module";

    private static string ViewOf(EmBlock b) => Path.Combine(b.Cell, "3d", b.Cell + ".c3d");

    /// <summary>The solved files of the way picked, where every one is there and is of the geometry as it stands: the final solve of the block with the wires where there is one, unless
    /// <paramref name="quick"/>. <paramref name="path"/> writes a file for its reader.</summary>
    public static Dictionary<string, (string File, IReadOnlyList<string> Ports)>? Solved(Inputs inp, JsonNode? state, Func<string, string> path, bool quick = false)
    {
        if (Folder(state) is not { } folder || state!["em3d"]?["blocks"] is not JsonObject had) return null;
        var files = new Dictionary<string, (string, IReadOnlyList<string>)>();
        string name = CircuitStep.Name(inp);
        foreach (var b in Blocks(inp, name))
        {
            if (!File.Exists(Path.Combine(folder, ViewOf(b)))) return null;
            if (!quick && Final(state, folder, b, name + "_pkg") is { } final) { files[b.Part] = (path((string)final["file"]!), EmBlocks.Ports(File.ReadLines(Path.Combine(Designer.Workspace!, (string)final["file"]!)))); continue; }
            if (had[b.Part] is not JsonObject one || Path.Combine(Designer.Workspace!, (string)one["file"]!) is var file && !Own(one, file) || !Is(one, Key(folder, b, name + "_pkg"))) return null;
            files[b.Part] = (path((string)one["file"]!), EmBlocks.Ports(File.ReadLines(file)));
        }
        return files;
    }

    /// <summary>A cell solved by itself, one that is no block of a packaged amplifier: its result where it is of the 3D view as it stands.</summary>
    internal static (string File, IReadOnlyList<string> Ports)? SolvedOne(JsonNode? state, EmBlock b, JsonObject? had, Func<string, string> path)
    {
        if (Folder(state) is not { } folder || had?[b.Part] is not JsonObject one || !File.Exists(Path.Combine(folder, ViewOf(b)))) return null;
        string file = Path.Combine(Designer.Workspace!, (string)one["file"]!);
        return Own(one, file) && Is(one, Key(folder, b, b.Cell)) ? (path((string)one["file"]!), EmBlocks.Ports(File.ReadLines(file))) : null;
    }

    /// <summary>Solves such a cell, into <paramref name="had"/>.</summary>
    internal static bool SolveOne(Inputs inp, JsonNode? id, JsonNode? state, EmBlock b, JsonObject had, JsonArray messages)
    {
        if (Folder(state) is not { } folder || !File.Exists(Path.Combine(folder, ViewOf(b)))) { messages.Add(Designer.Msg("error", $"Place first: {b.Cell} has no 3D view.")); return false; }
        return Solve(inp, id, folder, b.Cell, [b], had, 0.8, messages);
    }

    private static IReadOnlyList<PlacedCell>? Cells(Inputs inp, Heavy h, Phase4 p4, Phase4In q, JsonNode? id, JsonNode? state)
        => Networks.PackagedPlan(inp, h, id) is { } plan ? PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, plan, CircuitStep.Spec(inp, p4, q))) : null;

    private static bool AsPlaced(IReadOnlyList<PlacedCell> cells, string name, JsonNode? state, EmBlock b)
        => (string?)state?["p12"]?["drawn"]?[b.Cell] is { } then && then == (string?)(b.Part == "module" ? DrawnModule(cells, name) : Drawn(cells, name))[b.Cell];

    /// <summary>The Run button, and the Final one.</summary>
    public static JsonObject? Act(Inputs inp, Heavy h, JsonNode? id, JsonNode? state, JsonArray messages, bool final = false, JsonObject? set = null)
    {
        JsonObject? No(string why) { messages.Add(Designer.Msg("error", why)); return null; }
        if (Designer.Host is null || Designer.Staging is null) return No("3D EM works inside circuitRF.");
        var p4 = Networks.Compute(inp, h, state);
        if (ModuleStep.On(inp)) return ActModule(inp, p4, id, state, messages, final);
        string name = CircuitStep.Name(inp), product = name + "_pkg";
        var cells = Cells(inp, h, p4, InputStep.Compute(inp, p4, state), id, state);
        if (cells?.FirstOrDefault(c => c.Name == name + "_board_driveup") is not { } bench) return No("3D EM needs a package and a designed board.");
        if (Folder(state) is not { } folder) return No("Place the design first.");
        var blocks = Blocks(inp, name);
        foreach (var b in blocks)
            if (!File.Exists(Path.Combine(folder, ViewOf(b))) || !AsPlaced(cells, name, state, b)) return No($"Place the design again: {b.Title.ToLowerInvariant()} is not as designed.");

        if (ShieldStep.NotPlaced(inp, state) is { } height) return No(height);
        if (ShieldStep.On(inp) && inp.EmHow != "One solve") messages.Add(Designer.Msg("info", ShieldStep.SplitSaid));

        var em = state?["em3d"] is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
        var had = em["blocks"] as JsonObject ?? new JsonObject();
        em["blocks"] = had;
        const double Solves = 0.8;
        bool kept = KeepShapes(folder, product, blocks, state, em);
        if (!Ready(id, folder, product, blocks, messages)) return null;
        foreach (var b in blocks.Where(b => b.Part is "whole" or "package"))
            if (EmBlocks.Missing(bench.Cnl, product, b.Part == "whole" ? name + "_board" : null, PortsOf(Path.Combine(folder, ViewOf(b)))) is { Count: > 0 } gone)
                return No($"{b.Title}: the 3D view has no port {string.Join(", ", gone)}. Put {(gone.Count > 1 ? "them" : "it")} back, or Place again.");
        if (!SolveAll(inp, id, folder, product, blocks, em, final, Solves, messages, set)) return had.Count > 0 || kept ? new JsonObject { ["em3d"] = em } : null;

        // what is compared is the placed bench, and the solves in its place of lines and wires
        var (stands, missing) = PlacedBench.Read(id, state, bench.Name, bench.Cnl);
        if (stands is null) { messages.Add(Designer.Msg("error", missing!)); return new JsonObject { ["em3d"] = em }; }
        if (stands.Changed is { } edited) messages.Add(Designer.Msg("info", $"Compared on {bench.Name}, {edited}."));
        foreach (string old1 in Compared) em.Remove(old1);      // a comparison of what was solved before
        var now = new JsonObject { ["em3d"] = em.DeepClone(), ["p12"] = state!["p12"]!.DeepClone() };
        var on = new List<(string, string)> { ("circuit", stands.Cnl) };
        var (plan, sheets) = On3d(inp, cells);
        var (best, quick) = Both(inp, now);
        try { foreach (var files in new[] { quick, best }) if (files is not null) on.Add((files == best ? "em" : "quick", EmBlocks.On(stands.Cnl, product, name + "_board", files, Plates(inp, cells), plan, sheets))); }
        catch (ArgumentException e) { messages.Add(Designer.Msg("error", e.Message)); return new JsonObject { ["em3d"] = em }; }
        double lo = p4.Spec.Low, hi = p4.Spec.High;
        double[] fs = [lo, (lo + hi) / 2, hi];
        var runs = new JsonArray();
        double from = Solves;
        foreach (var (what, cnl) in on)
        {
            double to = from + (1 - Solves) / on.Count, mid = (from + to) / 2;
            Designer.Stage((inp.OnePath ? "Amplifier on " : "Doherty on ") + What(what, quick), from, mid);
            if (Simulated(inp, p4, id, cnl, "pa-em-" + what, fs, mid, to, messages) is not { } one) return new JsonObject { ["em3d"] = em };
            if (what == "quick") em["quick"] = new JsonObject { ["runs"] = one }; else runs.Add(one);
            from = to;
        }
        em["runs"] = runs;
        em["final"] = IsFinal(inp, now);
        em["how"] = inp.EmHow;
        ShieldStep.Mark(inp, em);
        ShieldStep.Steady(inp, id, on[^1].Item2, (lo + hi) / 2, em, messages);
        em["design"] = CircuitStep.DesignOf(bench.Cnl);
        em["f"] = Flat(fs);
        em["bench"] = Flat([.. CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, state)).Frequencies]);
        em["average"] = inp.AveragePower;
        messages.Add(Designer.Msg("info", $"Solved. Place again to get {name}_em_driveup, the schematic on these results."));
        return new JsonObject { ["em3d"] = em };
    }

    /// <summary>What the state holds of a comparison: the sweeps on line models and on the best solve, and those on the quick one beside a final.</summary>
    private static readonly string[] Compared = ["runs", "finals", "quick", "final"];

    /// <summary>The best solves there are, and the quick ones where the best has a final among them.</summary>
    private static (Dictionary<string, (string File, IReadOnlyList<string> Ports)> Best, Dictionary<string, (string File, IReadOnlyList<string> Ports)>? Quick) Both(Inputs inp, JsonNode state)
    {
        string Full(string f) => Path.GetFullPath(f, Designer.Workspace!).Replace('\\', '/');
        return (Solved(inp, state, Full)!, IsFinal(inp, state) && Wires(inp) != "Round" ? Quick(inp, state, Full) : null);
    }

    /// <summary>Whether the block with the wires stands on a final solve.</summary>
    private static bool IsFinal(Inputs inp, JsonNode state) => Folder(state) is { } folder && CircuitStep.Name(inp) is var name && Blocks(inp, name).Any(b => Final(state, folder, b, name + "_pkg") is not null);

    private static string What(string run, object? quick) => run switch { "circuit" => "line models", "quick" => "the quick 3D EM result", _ => quick is null ? "the 3D EM result" : "the final 3D EM result" };

    /// <summary>A bench's sweeps, and the loads its devices see at <paramref name="fs"/>.</summary>
    private static JsonObject? Simulated(Inputs inp, Phase4 p4, JsonNode? id, string cnl, string file, double[] fs, double mid, double to, JsonArray messages)
    {
        if (ReviewStep.Run(inp, id, Harmonic().Replace(cnl, $"MaxHarm={Harmonics(p4)}"), file, messages, partial: true) is not { } npy) return null;
        var one = new JsonObject { ["pout"] = Flat(npy.Reals("Pout_dBm").Values), ["eff"] = Flat(npy.Reals("Eff_pct").Values), ["gain"] = Flat(npy.Reals("Gain_dB").Values), ["drives"] = npy.Reals("Eff_pct").Shape[^1] };
        var (all, why) = ReviewStep.States(inp, id, cnl, fs, mid, to, messages, partial: true);
        if (why is not null) messages.Add(Designer.Msg("warning", why));
        if (all is { } states)
            one["loads"] = new JsonArray([.. states.Select(s => (JsonNode)new JsonArray([.. s.Loads.Take(3).Select(l => (JsonNode)new JsonArray([.. l.Select(z => (JsonNode)Flat([z.Real, z.Imaginary]))]))]))]);
        return one;
    }

    /// <summary>Solves what has changed, into <paramref name="had"/>; false when one gave no result.</summary>
    private static bool Solve(Inputs inp, JsonNode? id, string folder, string product, IReadOnlyList<EmBlock> blocks, JsonObject had, double share, JsonArray messages, JsonNode? drawn = null, JsonObject? set = null)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            string key = Key(folder, b, product);
            if (had[b.Part] is JsonObject one && Is(one, key) && Own(one, Path.Combine(Designer.Workspace!, (string)one["file"]!))) continue;
            // a final solve is the quick one too, where that has its wires as drawn
            if (Wires(inp) == "Round" && Final(new JsonObject { ["em3d"] = new JsonObject { ["drawn"] = drawn?.DeepClone() } }, folder, b, product) is { } final)
            {
                var copy = (JsonObject)final.DeepClone();
                copy["key"] = key;
                had[b.Part] = copy;
                continue;
            }
            var reply = new JsonObject { ["touchstone"] = Left(folder, b, product) };
            if (reply["touchstone"] is null)
            {
                Designer.Say($"3D EM: {b.Title.ToLowerInvariant()}{(blocks.Count > 1 ? $", {i + 1} of {blocks.Count}" : "")}", share * i / blocks.Count);
                reply = Designer.Host!(id, new JsonObject { ["call"] = "simulate", ["cnl"] = Path.GetRelativePath(Designer.Workspace!, Path.Combine(folder, ViewOf(b))).Replace('\\', '/'), ["otherwise"] = Otherwise(b) });
            }
            if ((string?)reply["touchstone"] is not { } made)
            {
                if (Divided(inp, b, reply, messages, set)) return false;
                messages.Add(Designer.Msg("error", $"{b.Title}: {(string?)reply["error"] ?? "no result"}"));
                if (HasWires(b) && inp.EmBond == "As drawn") messages.Add(Designer.Msg("info", "Change Mesh at a little, then Place: another mesh often works. Or set Wire bonds to Ribbon per array."));
                return false;      // what was solved before it stays solved
            }
            Warnings(b, reply, messages);
            had[b.Part] = Entry(key, made);
        }
        return true;
    }

    /// <summary>What circuitRF's question about a run too large for the computer offers beside running it anyway: one solve of everything can be divided.</summary>
    private static string? Otherwise(EmBlock b) => b.Part == "whole" ? "Use Split" : null;

    /// <summary>Whether a run was not made because it is too large: "Use Split" sets that, and where nobody could be asked, how to is said.</summary>
    private static bool Divided(Inputs inp, EmBlock b, JsonObject reply, JsonArray messages, JsonObject? set)
    {
        if ((string?)reply["reason"] != "memory" || Otherwise(b) is null) return false;
        if ((bool?)reply["otherwise"] == true && set is not null)
        {
            set["emHow"] = "Split";
            messages.Add(Designer.Msg("info", $"Solve is Split now: package, {(ShieldStep.On(inp) ? "boards" : "input board, output board")}. Place, then Run 3D EM."));
            return true;
        }
        messages.Add(Designer.Msg("error", $"{b.Title}: {(string?)reply["error"]}"));
        messages.Add(Designer.Msg("info", $"Solve ▸ Split takes less memory: {(ShieldStep.On(inp) ? "two" : "three")} smaller solves (headless: --set emHow=Split, then --place)."));
        return true;
    }

    private static void Warnings(EmBlock b, JsonObject reply, JsonArray messages)
    {
        foreach (var m in (reply["messages"] as JsonArray ?? []).OfType<JsonObject>().Where(m => (string?)m["severity"] == "warning").Take(3))
            messages.Add(Designer.Msg("warning", $"{b.Title}: {(string?)m["text"]}"));
    }

    /// <summary>A solve as the state keeps it: the geometry it is of, its file, and what it took.</summary>
    private static JsonObject Entry(string key, string made)
    {
        var cost = File.ReadLines(made).TakeWhile(l => l.StartsWith('!')).Select(l => Cost().Match(l)).Where(m => m.Success).ToList();
        string Of(string group) => cost.Select(m => m.Groups[group].Value).FirstOrDefault(v => v.Length > 0) ?? "";
        return new JsonObject
        {
            ["key"] = key, ["file"] = Path.GetRelativePath(Designer.Workspace!, made).Replace('\\', '/'), ["tets"] = Of("tets"), ["wall"] = Of("wall"), ["peak"] = Of("peak"), ["stamp"] = Stamp(made),
        };
    }

    /// <summary>What a rematch simulates on: a board's bench with the solved package in it, its drain loops made longer or shorter, the same on every solve, the boards' too, the loops by their rows' names, H, and the same with other lines: the half boards on their line models, with what their solves had beside those of <paramref name="cells"/>. In one solve everything moves on the models of all of it, held to the solve the same way. Null when the design is not solved as it stands.</summary>
    public static (Func<string, double[], string> Package, Func<string, double[], string> All, (string Name, double L)[] Loops, Func<Func<IReadOnlyList<PlacedCell>, string, double[], string>?> Lines)? Trial(Inputs inp, JsonNode? id, JsonNode? state, IReadOnlyList<PlacedCell> cells, double at, JsonArray messages)
    {
        if (ShieldStep.On(inp) || Solved(inp, state, f => Path.GetFullPath(f, Designer.Workspace!).Replace('\\', '/')) is not { } files) return null;
        string name = CircuitStep.Name(inp), product = name + "_pkg", board = name + "_board";
        if (cells.FirstOrDefault(c => c.Name == board + "_driveup") is not { } bench) return null;
        var plates = Plates(inp, cells);
        var (plan, sheets) = On3d(inp, cells);
        if (files.TryGetValue("whole", out var one))
        {
            if (plan is null) return null;
            string model = name + "_whole_lines", metal = name + "_metal";
            files["whole"] = one = Truest(inp, state, one, IsFinal(inp, state!), messages);
            if (EmBlocks.Metal(bench.Cnl, product, metal) is not { } own || EmBlocks.ModelledWhole(bench.Cnl, product, board, one.Ports, plan, model) is not { } drawn
                || Beside(inp, id, one, EmBlocks.Uses(bench.Cnl, drawn) + drawn, model, messages) is not { } held) return null;
            // no port of the solve stands at a lead, so a loop is what the package's models have there
            var (turns, rows) = inp.EmWires ? Pairs(inp, id, EmBlocks.Uses(bench.Cnl, own.Cell) + own.Cell + $"{metal}:M", own.Ports, at, messages) : ([], []);
            string As(string cnl, double[] by)
            {
                string on = EmBlocks.On(cnl, product, board, files, plates, plan, sheets, new Dictionary<string, (string, string, string)> { ["whole"] = (model, EmBlocks.ModelledWhole(cnl, product, board, one.Ports, plan, model)!, held) });
                return turns.Count == 0 ? on : EmBlocks.Resized(on, own.Ports, turns, by);
            }
            // a chip, a bias: the solve itself. A wire longer or shorter: its models
            string Whole(string cnl, double[] by) => turns.Count == 0 ? EmBlocks.On(cnl, product, board, files, plates, plan, sheets) : As(cnl, by);
            return (Whole, Whole, [.. rows.Zip(turns.SelectMany(p => p.Chip is null ? [p.Series] : new[] { p.Series, p.Shunt }))], () => (_, cnl, by) => As(cnl, by));
        }
        files["package"] = Truest(inp, state, files["package"], IsFinal(inp, state!), messages);
        var package = new Dictionary<string, (string, IReadOnlyList<string>)> { ["package"] = files["package"] };
        var ports = package["package"].Item2;
        var (pairs, names) = inp.EmWires ? Pairs(inp, id, $"SnP:EMP File=\"{package["package"].Item1}\" NumPorts={ports.Count}", ports, at, messages) : ([], []);
        Func<string, double[], string> On(IReadOnlyDictionary<string, (string, IReadOnlyList<string>)> solves) => (cnl, by) =>
        {
            string on = EmBlocks.On(cnl, product, board, solves, plates, plan, sheets);
            return pairs.Count == 0 ? on : EmBlocks.Resized(on, ports, pairs, by);
        };
        return (On(package), On(files), [.. names.Zip(pairs.SelectMany(p => p.Chip is null ? [p.Series] : new[] { p.Series, p.Shunt }))], Lines);

        Func<IReadOnlyList<PlacedCell>, string, double[], string>? Lines()
        {
            if (plan is null) return null;
            var beside = new Dictionary<string, string>();
            foreach (var part in new[] { "input", "output" })
            {
                if (Side(cells, part) is not { } side || Beside(inp, id, files[part], EmBlocks.Modelled(side, files[part].Item2, plan, Modelled(part)), Modelled(part), messages) is not { } file) return null;
                beside[part] = file;
            }
            return (moved, cnl, by) =>
            {
                string on = EmBlocks.On(cnl, product, board, files, plates, plan, sheets, beside.ToDictionary(b => b.Key, b => (Modelled(b.Key), EmBlocks.Modelled(Side(moved, b.Key)!, files[b.Key].Item2, plan, Modelled(b.Key)), b.Value)));
                return pairs.Count == 0 ? on : EmBlocks.Resized(on, ports, pairs, by);
            };
        }
        PlacedCell? Side(IReadOnlyList<PlacedCell> of, string part) => of.FirstOrDefault(c => c.Name == name + (part == "input" ? "_emin" : "_emout"));
        string Modelled(string part) => $"{name}_{part}_lines";
    }

    /// <summary>What Tune parts simulates on: the board's bench as it is, on its models, with the package's wire loops made longer or shorter as a rematch has them (<see cref="Trial"/>).</summary>
    public static (Func<string, double[], string> Package, Func<string, double[], string> All, (string Name, double L)[] Loops, Func<Func<IReadOnlyList<PlacedCell>, string, double[], string>?> Lines)? OnModels(Inputs inp, JsonNode? id, IReadOnlyList<PlacedCell> cells, double at, JsonArray messages)
    {
        string name = CircuitStep.Name(inp), product = name + "_pkg", metal = name + "_metal";
        if (cells.FirstOrDefault(c => c.Name == name + "_board_driveup") is not { } bench || EmBlocks.Apart(bench.Cnl, product, metal) is not { } own) return null;
        var (turns, rows) = Pairs(inp, id, EmBlocks.Uses(bench.Cnl, own.Cell) + own.Cell + $"{metal}:M", own.Ports, at, messages);
        string By(string cnl, double[] by) => turns.Count == 0 ? cnl : EmBlocks.Resized(EmBlocks.Apart(cnl, product, metal)!.Value.Bench, own.Ports, turns, by);
        return (By, By, [.. rows.Zip(turns.SelectMany(p => p.Chip is null ? [p.Series] : new[] { p.Series, p.Shunt }))], () => (_, cnl, by) => By(cnl, by));
    }

    /// <summary>The file of what a half board's solve has beside its line models, <paramref name="model"/>, at two hundred frequencies up to the solve's top; null when a simulation fails.</summary>
    private static string? Beside(Inputs inp, JsonNode? id, (string File, IReadOnlyList<string> Ports) solve, string model, string name, JsonArray messages)
    {
        int n = solve.Ports.Count;
        string nets = string.Join(' ', Enumerable.Range(1, n).Select(k => $"a{k}"));
        double top = double.Parse(File.ReadLines(solve.File).Last(l => l.Length > 0 && !char.IsWhiteSpace(l[0]) && l[0] is not ('!' or '#')).Split((char[]?)null, 2)[0], CultureInfo.InvariantCulture) * Unit(solve.File);
        (double[] F, List<Complex[,]> S)? S(string block, string stem)
        {
            var cnl = new StringBuilder(block);
            for (int k = 1; k <= n; k++) cnl.Append(CultureInfo.InvariantCulture, $"Term:T{k} a{k} 0 Num={k} Z=50\n");
            cnl.Append(CultureInfo.InvariantCulture, $"analysis SP1 type=sparam start={top / 200:R} stop={top:R} npts=200\n");
            return TuneStep.Run(inp, id, cnl.ToString(), stem, messages, "Rematch on 3D") is { } npy ? npy.SMatrix("S", n) : null;
        }
        if (S($"SnP:EMS {nets} NumPorts={n} File=\"{solve.File}\"\n", "pa-em-side") is not { } solved || S($"{model}{name}:M {nets}\n", "pa-em-lines") is not { } lines) return null;
        var text = new StringBuilder("# Hz S RI R 50\n");
        void Row(double f, Func<int, int, Complex> v)
        {
            text.Append(CultureInfo.InvariantCulture, $"{f:R}");
            for (int i = 0; i < n; i++) { for (int j = 0; j < n; j++) text.Append(CultureInfo.InvariantCulture, $" {v(i, j).Real:G12} {v(i, j).Imaginary:G12}"); text.Append('\n'); }
        }
        Row(0, (i, j) => i == j ? 1 : 0);
        foreach (var (s, k) in solved.S.Select((s, k) => (s, k))) { var b = EmBlocks.Beside(s, lines.S[k]); Row(top * (k + 1) / 200, (i, j) => b[i, j]); }
        string file = Path.GetFullPath(Path.Combine(Designer.Staging!, $"{name}.s{n}p")).Replace('\\', '/');
        File.WriteAllText(file, text.ToString());
        return file;

        static double Unit(string file) => File.ReadLines(file).First(l => l.StartsWith('#')).ToUpperInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is var o && o.Contains("GHZ") ? 1e9 : o.Contains("MHZ") ? 1e6 : o.Contains("KHZ") ? 1e3 : 1;
    }

    /// <summary>The wire loops as <paramref name="metal"/>, the package's solve or its models as a part without its nets, has them at <paramref name="at"/>, Hz, with their rows' names: from each drain pad to its lead, or in a package that holds the
    /// combiner to the line between the dies, and to its shunt capacitor where it has one; and from each gate to its capacitor.</summary>
    private static (IReadOnlyList<EmBlocks.LoopPair> Pairs, IReadOnlyList<string> Names) Pairs(Inputs inp, JsonNode? id, string metal, IReadOnlyList<string> ports, double at, JsonArray messages)
    {
        // the product's pins are IN_M IN_P OUT_M OUT_P, or IN_M IN_P OUT_P with the combiner inside
        bool joined = ports.Contains("TIM.A");
        // with one path, IN_F OUT_F
        string Pad(PaPath p, string pin) => $"X{p.Upper}1.{pin}";
        var paths = inp.Paths.Select(q => q.Path).ToArray();
        var wanted = paths.Select((p, k) => (Row: p.Id, Pad: Pad(p, "D"), Lead: !joined ? $"P{paths.Length + k + 1}" : k == 0 ? "TIM.A" : "P3", Chip: $"CS{p.Upper}.T")).ToList();
        if (joined) wanted.Insert(1, ("main onward", "XP1.D", "TIM.B", ""));
        if (wanted.Any(w => !ports.Contains(w.Pad) || !ports.Contains(w.Lead))) return ([], []);
        // from a gate's capacitor to the gate
        wanted.AddRange(paths.Select(p => (p.Id + " gate", Pad(p, "G"), $"CI{p.Upper}.T", "")).Where(w => ports.Contains(w.Item2) && ports.Contains(w.Item3)));
        int n = ports.Count;
        string nets = string.Join(' ', ports.Select((_, k) => $"a{k + 1}"));
        var cnl = new StringBuilder(metal.Contains(" File=", StringComparison.Ordinal) ? metal.Replace(" File=", $" {nets} File=") : $"{metal} {nets}").Append('\n');
        for (int k = 0; k < n; k++) cnl.Append(CultureInfo.InvariantCulture, $"Term:T{k + 1} a{k + 1} 0 Num={k + 1} Z=50\n");
        cnl.Append(CultureInfo.InvariantCulture, $"analysis SP1 type=sparam start={at:R} stop={at * 1.001:R} npts=2\n");
        if (TuneStep.Run(inp, id, cnl.ToString(), "pa-em-loops", messages, "Rematch on 3D") is not { } npy) return ([], []);
        // with every other port shorted, what is left between two is the wires alone: the pads' capacitance to ground is out of it
        var y = Networks.ZFromS([.. npy.SMatrix("S", n).S[0].Cast<Complex>().Select(s => -s)], n, 1 / 50.0);      // Y of S is Z of −S
        double Between(string a, string b) => 2 * Math.PI * at * y[ports.ToList().IndexOf(a), ports.ToList().IndexOf(b)].Imaginary;     // 1/L, H⁻¹
        var (pairs, names) = (new List<EmBlocks.LoopPair>(), new List<string>());
        foreach (var w in wanted)
        {
            string series = w.Row.Contains(' ') ? w.Row : w.Row + " series";
            names.Add(series);
            if (!ports.Contains(w.Chip)) { pairs.Add(new(w.Pad, w.Lead, null, 1 / Between(w.Pad, w.Lead), 0, 0)); continue; }
            names.Add(w.Row + " shunt");
            double both = -Between(w.Lead, w.Chip), one = Between(w.Pad, w.Lead) - both, two = Between(w.Pad, w.Chip) - both, det = one * two - both * both;
            pairs.Add(new(w.Pad, w.Lead, w.Chip, two / det, one / det, -both / det));
        }
        return pairs.Any(p => !(p.Series > 0) || p.Chip is not null && !(p.Shunt > 0)) ? ([], []) : (pairs, names);
    }
    /// <summary>The board that was solved on, and whether the package is fed by sheets at its lines' ends (a leadless one).</summary>
    private static (EmPlan? Plan, bool Sheets) On3d(Inputs inp, IReadOnlyList<PlacedCell> cells)
    {
        if (inp.PcbTechnology is null) return (null, false);
        var (h, er) = Laminate.Slab(inp.PcbTechnology);
        return (new EmPlan(false, 0, 0, h, er), cells.FirstOrDefault(c => c.Role == "product")?.Derive is { } derive && (string?)JsonNode.Parse(derive)?["ports3d"] == "sheet");
    }

    private static IReadOnlyDictionary<string, double> Plates(Inputs inp, IReadOnlyList<PlacedCell> cells) => EmBlocks.Plates(cells, DieTechnology.Of(inp, null).Top, DieTechnology.Er(inp));

    /// <summary>The cells Place adds once the design as it stands is solved: its schematic on the 3D results, with a bench.</summary>
    public static IReadOnlyList<PlacedCell> Placed(Inputs inp, Phase4 p4, IReadOnlyList<PlacedCell> cells, JsonNode? state)
    {
        string name = CircuitStep.Name(inp);
        if (Blocks(inp, name).Any(b => !AsPlaced(cells, name, state, b)) || Solved(inp, state, f => f) is not { } files) return [];
        var (plan, sheets) = On3d(inp, cells);
        return [.. EmBlocks.Placed(name, cells, files, Plates(inp, cells), plan, sheets).Select(c => c with { Cnl = Harmonic().Replace(c.Cnl, m => c.Role == "dpd" ? m.Value : $"MaxHarm={Harmonics(p4)}") })];
    }

    private static JsonArray Flat(IEnumerable<double> v) => new([.. v.Select(x => double.IsFinite(x) ? (JsonNode?)JsonValue.Create(double.Parse(x.ToString("G6", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture)) : null)]);
    private static double[] Doubles(JsonNode? n) => [.. (n as JsonArray ?? []).Select(v => (double?)v ?? double.NaN)];

    /// <summary>A sweep's efficiency and gain at an output power, dBm, at one frequency; its last when it does not reach it.</summary>
    private static double At(double[] pout, double[] v, double dbm)
    {
        int i = Array.FindIndex(pout, p => p >= dbm);
        return i < 0 ? double.NaN : i == 0 ? v[0] : v[i - 1] + (v[i] - v[i - 1]) * (dbm - pout[i - 1]) / (pout[i] - pout[i - 1]);
    }

    /// <summary>The page: what is solved, the comparison, the plots.</summary>
    public static void Show(Inputs inp, Heavy h, Phase4 p4, Phase4In q, JsonNode? id, JsonNode? state, JsonObject ro, JsonObject steps, JsonObject views, List<double> payload, JsonObject enabled)
    {
        string name = CircuitStep.Name(inp);
        ro["emTable"] = Designer.Table([""], [""], []);
        ro["emLoads"] = Designer.Table([""], [""], []);
        var had = state?["em3d"]?["blocks"] as JsonObject;
        string? folder = Folder(state);
        bool module = ModuleStep.On(inp);
        var cells = folder is null ? null : module ? ModuleCells(inp, p4, CircuitStep.Spec(inp, p4, q)) : Cells(inp, h, p4, q, id, state);
        ShieldStep.Show(inp, p4, id, state, cells, ro, enabled, views);
        bool placed = false;
        // an edit not yet saved shows without a press
        var open = folder is null || Designer.Host is null ? new JsonObject() : Designer.Host(id, new JsonObject { ["call"] = "unsaved" });
        ro["emBlocks"] = Designer.Table(["Solve", "Wire bonds", "Tetrahedra", "Time", "Memory", ""], ["", "", "", "", "", ""], [.. Blocks(inp, name).SelectMany(b =>
        {
            bool drawn = folder is not null && File.Exists(Path.Combine(folder, ViewOf(b))) && AsPlaced(cells!, name, state, b);
            placed |= drawn;
            string by = !drawn ? "" : Unsaved(open, StandsOn(folder!, b, name + "_pkg")).Length > 0 ? ", edits not saved" : OnlyMesh(folder!, b, name + "_pkg", state) ? ", mesh set by hand" : Edited(folder!, b, name + "_pkg").Length > 0 ? ", edited" : "";
            string[] Row(string title, JsonNode? of, Func<string> key) => of is not JsonObject one || Path.Combine(Designer.Workspace!, (string)one["file"]!) is var file && !File.Exists(file) ? [title, "", "", "", "", drawn ? "not solved" + by : "place first"]
                : [title, HasWires(b) ? EmSolves.WiresUsed(file) : "", (string?)one["tets"] ?? "", (string?)one["wall"] ?? "", (string?)one["peak"] ?? "", !drawn || !Is(one, key()) || !Own(one, file) ? "changed, solve again" : "solved" + by];
            string[] quick = Row(b.Title, had?[b.Part], () => Key(folder!, b, name + "_pkg"));
            return HasWires(b) && Wires(inp) != "Round" ? new[] { quick, Row(b.Title + ", final", state?["em3d"]?["drawn"]?[b.Part], () => FinalKey(folder!, b, name + "_pkg")) } : [quick];
        })]);
        if (state?["em3d"] is not JsonObject em || em["runs"] is not JsonArray { Count: 2 } runs)
        {
            ro["emInfo"] = placed && module ? "Solves the placed module and its wires, then simulates the line-up on them." : placed ? $"Solves the placed board, package and wires, then simulates the {(inp.OnePath ? "amplifier" : "Doherty")} on them." : "Place the design, then run.";
            steps["em3d"] = "notStarted";
            return;
        }
        bool same = cells?.FirstOrDefault(c => c.Name == (module ? PaModule.Product(name) + "_driveup" : name + "_board_driveup")) is { } bench && CircuitStep.DesignOf(bench.Cnl) == (string?)em["design"] && Solved(inp, state, f => f) is not null && (module || (string?)em["how"] == inp.EmHow);
        double[] fs = Doubles(em["f"]), bf = Doubles(em["bench"]);
        double average = 10 * Math.Log10(1e3 * (double)em["average"]!);
        ro["emInfo"] = same ? $"{(module ? "The line-up; final stage alone below" : (string?)em["how"])}, to {Harmonics(p4)} harmonics. Back-off is {F(average, "0.0")} dBm." : "The design has changed. Run again.";
        steps["em3d"] = same ? "done" : "attention";
        int n = (int)runs[0]!["drives"]!;
        (double[] P, double[] E, double[] G)[] Sweeps(JsonArray of, int k) => [.. Enumerable.Range(0, bf.Length).Select(i => (Doubles(of[k]!["pout"])[(i * n)..((i + 1) * n)], Doubles(of[k]!["eff"])[(i * n)..((i + 1) * n)], Doubles(of[k]!["gain"])[(i * n)..((i + 1) * n)]))];
        var (circuit, solved) = (Sweeps(runs, 0), Sweeps(runs, 1));
        string best = (bool?)em["final"] == true ? "3D final" : "3D quick";
        ro["emTable"] = Designer.Table(["", "", .. bf.Select(f => Designer.Fq(f))], ["", "", .. bf.Select(_ => "")], [.. Rows("", runs, em["quick"]?["runs"]), .. em["finals"] is JsonArray { Count: 2 } finals ? Rows("Final stage: ", finals, em["quick"]?["finals"]) : []]);
        IEnumerable<string[]> Rows(string of, JsonArray pair, JsonNode? quick) => new (string Name, Func<(double[] P, double[] E, double[] G), string> Of)[]
        {
            ("Peak power, dBm", s => F(s.P.Max(), "0.0")), ("Efficiency at peak, %", s => F(s.E[Array.IndexOf(s.P, s.P.Max())], "0.0")),
            ("Efficiency at back-off, %", s => F(At(s.P, s.E, average), "0.0")), ("Gain at back-off, dB", s => F(At(s.P, s.G, average), "0.0")),
        }.SelectMany(r => new[] { (string[])[of.Length > 0 ? of + char.ToLowerInvariant(r.Name[0]) + r.Name[1..] : r.Name, "circuit", .. Sweeps(pair, 0).Select(r.Of)], quick is null ? [] : ["", "3D quick", .. Sweeps([quick.DeepClone()], 0).Select(r.Of)], ["", best, .. Sweeps(pair, 1).Select(r.Of)] }.Where(l => l.Length > 0));

        static string Z(Complex z) => $"{F(z.Real, "0.0")}{(z.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(z.Imaginary), "0.0")}".Replace('-', '−');
        static Complex Pair(JsonNode? v) => Doubles(v) is [var re, var im] ? new(re, im) : new(double.NaN, double.NaN);
        // equal impedances read 1, whatever they are
        static double Vswr(Complex a, Complex b) { double s = ((b - a) / (b + Complex.Conjugate(a))).Magnitude; return s < 1 ? (1 + s) / (1 - s) : double.PositiveInfinity; }
        string[] each = [.. Loadlines.Reads(inp.OnePath, false).Select(q => q.Name)];
        if (runs[0]!["loads"] is JsonArray a && runs[1]!["loads"] is JsonArray b)
        {
            var rows = new List<string[]>();
            for (int k = 0; k < each.Length; k++)
                for (int m = 0; m < 2; m++)
                {
                    Complex[] za = [.. a[k]![m]!.AsArray().Select(Pair)], zb = [.. b[k]![m]!.AsArray().Select(Pair)];
                    rows.Add([m == 0 ? each[k] : "", m == 0 ? "f0" : "2f0", Z(za[1]), Z(zb[1]), .. za.Zip(zb, (x, y) => F(Vswr(x, y), "0.00"))]);
                }
            ro["emLoads"] = Designer.Table(["Load, Ω", "", "Circuit, centre", "3D EM, centre", .. fs.Select(f => $"VSWR {Designer.Fq(f)}")], ["", "", "", "", "", "", ""], [.. rows]);
        }
        if (!same) return;

        int c0 = bf.Length / 2;
        foreach (var (view2, cube, title, unit, of) in new (string, string, string, string, Func<(double[] P, double[] E, double[] G), double[]>)[] { ("emEff", "Efficiency", "Efficiency", "%", s => s.E), ("emGain", "Gain", "Gain", "dB", s => s.G) })
        {
            var d = new PlotData(payload);
            var traces = new JsonArray();
            foreach (var (who, sweep, color) in new[] { ("Circuit", circuit[c0], "blue"), ("3D EM", solved[c0], "red") })
            {
                string data = who[^2..], axis = "p" + data;     // a cube's name has no space in it
                d.Axis(axis, "dBm", sweep.P).Real(data, [axis], of(sweep), unit);
                traces.Add(new JsonObject { ["cube"] = data, ["label"] = who, ["color"] = color });
            }
            views[view2] = d.View(new JsonObject { ["title"] = $"{title}, {Designer.Fq(bf[c0])}", ["x"] = new JsonObject { ["label"] = "Output power, dBm" }, ["y"] = new JsonObject { ["label"] = $"{cube}, {unit}" }, ["traces"] = traces });
        }
        if (runs[0]!["loads"] is not JsonArray la || runs[1]!["loads"] is not JsonArray lb) return;
        Complex[][][] All(JsonArray l) => [.. l.Select(k => k!.AsArray().Select(m => m!.AsArray().Select(Pair).ToArray()).ToArray())];
        double z0 = ReviewStep.Reference([.. All(la), .. All(lb)]);
        for (int k = 0; k < each.Length; k++)
        {
            var d = new PlotData(payload).Axis("freq", "Hz", fs);
            var traces = new JsonArray();
            foreach (var (who, all, color) in new[] { ("Circuit", All(la), "blue"), ("3D EM", All(lb), "red") })
                for (int m = 0; m < 2; m++)
                {
                    string cube = $"{(who[0] == 'C' ? "C" : "E")}{m + 1}";
                    d.Cx(cube, ["freq"], [.. all[k][m].Select(z => (z - z0) / (z + z0))]);
                    traces.Add(new JsonObject { ["cube"] = cube, ["label"] = $"{who} {(m == 0 ? "f0" : "2f0")}", ["color"] = color, ["width"] = 1, ["glyph"] = m == 0 ? "circle" : "triangle", ["glyphsize"] = 4, ["glyphcolor"] = color });
                }
            views[(inp.OnePath ? "emLoadOne" : "emLoad") + k] = d.View(new JsonObject { ["title"] = $"{each[k]}; {F(z0, "0")} Ω chart", ["x"] = new JsonObject { ["label"] = " " }, ["traces"] = traces });
        }
    }
}
