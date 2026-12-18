// Phase 5 (DOH-12, §9.1): Place writes the design as cells — a block for each device, input and output network, the
// combiner and the bias, the amplifier around them and the drive-up bench — and Update Schematic changes the named values
// the tool wrote there (X7), listing a value changed by hand as a conflict and keeping it (D-8).
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.Doherty;

namespace CircuitRF.Doherty.Plugin;

internal static class CircuitStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);

    /// <summary>The design Place writes: the Input step's design applied to the phase-4 output, through its splitter when
    /// the Input step designed one (an ideal transformer to each gate's source resistance, assumed), else as two
    /// drives, each gate with its own source as the evaluator drives it.</summary>
    public static PlaceSpec Spec(Inputs inp, Phase4 p4, Phase4In q)
    {
        var problem = q.Designed is { } ds ? InputDesign.Apply(q.Matched, ds.Vars) : q.Matched;
        return new PlaceSpec
        {
            Name = Name(inp), Problem = problem, Output = p4.Design, Dies = [inp.MainDies, inp.PeakDies],
            Frequencies = Evaluator.Linspace(p4.Spec.Low, p4.Spec.High, 5), Drives = Evaluator.Linspace(0.1, 1, 10),
            Splitter = q.Split?.Design,
        };
    }

    private static string Drives(Phase4In q) => q.Split is null
        ? "two drives (no splitter designed, assumed)" : "through the splitter, ideal transformer to each gate (assumed)";

    public static string Name(Inputs inp) => string.IsNullOrWhiteSpace(inp.PlaceName) ? "Doherty" : inp.PlaceName.Trim();

    /// <summary>Cells whose values Update Schematic keeps in step: the blocks (the amplifier and bench hold the designer's
    /// own choices once placed).</summary>
    private static IEnumerable<PlacedCell> Blocks(IReadOnlyList<PlacedCell> cells) => cells.Where(c => c.Role == "block");

    /// <summary>The <c>placed</c> answer: each cell's netlist staged, leaves first, and the state recording what was written.</summary>
    public static JsonObject Commit(JsonNode? id, Inputs inp, Heavy h, Phase4 p4, Phase4In q, JsonNode? state, string staging)
    {
        var placed = new JsonObject { ["type"] = "placed", ["id"] = id?.DeepClone() };
        IReadOnlyList<PlacedCell> cells;
        var notes = new JsonArray();
        try
        {
            var spec = Spec(inp, p4, q);
            cells = Placement.Cells(spec);
            // packaged (§8.10): the dies, capacitors, package and wires as one product cell, placed by circuitRF in the package's frame
            if (inp.Package.Trim().Length > 0 && Networks.PackagedPlan(inp, h, id) is { } plan)
            {
                if (plan.Misfit is { } misfit) notes.Add(Designer.Msg("warning", $"Packaged: {misfit}."));
                var pkgCells = PackagedPlacement.Cells(new PackagedSpec
                {
                    Place = spec, Package = plan.Frame, Parts = plan.Parts,
                    Wires = inp.Wires.ToDictionary(w => w.Array, w => (w.Count, w.Mil * 25.4e-6)),
                });
                cells = [.. cells, .. pkgCells];
                notes.Add(Designer.Msg("info", $"Packaged as {pkgCells[^1].Name} in {plan.Frame.Type}: GaAs die technology, 44 mil board lines, wires {F(1e3 * 0.3e-3, "0.#")} mm over the higher foot (assumed)."));
            }
        }
        catch (ArgumentException e)
        {
            placed["cells"] = new JsonArray();
            placed["messages"] = new JsonArray(Designer.Msg("error", e.Message));
            return placed;
        }
        var list = new JsonArray();
        foreach (var c in cells)
        {
            string file = Path.Combine(staging, c.Name + ".cnl");
            File.WriteAllText(file, c.Cnl);
            var files = new JsonArray(c.Name + ".cnl");
            foreach (var (fname, text) in c.Files) { File.WriteAllText(Path.Combine(staging, fname), text); files.Add(fname); }
            var entry = new JsonObject { ["name"] = c.Name, ["files"] = files };
            if (c.Derive is { } derive) entry["derive"] = JsonNode.Parse(derive);
            list.Add(entry);
        }
        placed["cells"] = list;
        notes.Insert(0, Designer.Msg("info",
            $"Placed {cells.Count} cells; level-1 devices, {Drives(q)}. Open {Name(inp)}_driveup to simulate."));
        placed["messages"] = notes;
        var merged = state is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
        merged["p12"] = new JsonObject { ["name"] = Name(inp), ["written"] = Written(Blocks(cells)), ["conflicts"] = new JsonArray() };
        placed["state"] = merged;
        return placed;
    }

    private static JsonObject Written(IEnumerable<PlacedCell> cells)
    {
        var w = new JsonObject();
        foreach (var c in cells)
        {
            var o = new JsonObject();
            foreach (var (k, v) in c.Values) o[k] = v;
            w[c.Name] = o;
        }
        return w;
    }

    /// <summary>Every value the tool would write now that differs from what it last wrote: (cell, name, written, now).</summary>
    private static List<(string Cell, string Name, string Was, string Now)> Changes(Inputs inp, Phase4 p4, Phase4In q, JsonObject p12)
    {
        var list = new List<(string, string, string, string)>();
        if (p12["written"] is not JsonObject written) return list;
        IReadOnlyList<PlacedCell> cells;
        try { cells = Placement.Cells(Spec(inp, p4, q)); } catch (ArgumentException) { return list; }
        foreach (var c in Blocks(cells))
        {
            if (written[c.Name] is not JsonObject was) { list.Add((c.Name, "(cell)", "", "new block: place again")); continue; }
            foreach (var (k, v) in c.Values)
                if ((string?)was[k] != v) list.Add((c.Name, k, (string?)was[k] ?? "", v));
        }
        return list;
    }

    /// <summary>Update Schematic (<c>update</c>), "use the tool's" on the listed conflicts (<c>useTool</c>), keep the
    /// schematic's values and pin them (<c>keepSchematic</c>), and read the placed values back (<c>readBack</c>).</summary>
    public static JsonObject? Act(string action, JsonNode? id, Inputs inp, Phase4 p4, Phase4In q, JsonNode? state, JsonArray messages)
    {
        if (action == "runBench") return Run(id, inp, p4, q, state, messages);
        if (state?["p12"] is not JsonObject p12) { messages.Add(Designer.Msg("warning", "Place the design first.")); return null; }
        p12 = (JsonObject)p12.DeepClone();
        var written = (JsonObject)p12["written"]!;
        var conflicts = p12["conflicts"] as JsonArray ?? new JsonArray();
        if (Designer.Host is null) { messages.Add(Designer.Msg("error", "Update Schematic runs inside circuitRF.")); return null; }

        if (action == "keepSchematic")
        {
            var pinned = p12["pinned"] as JsonObject ?? new JsonObject();
            foreach (var c in conflicts.OfType<JsonObject>())
            {
                string cell = (string)c["cell"]!, name = (string)c["name"]!;
                ((JsonObject)written[cell]!)[name] = c["found"]?.DeepClone();
                (pinned[cell] ??= new JsonObject()).AsObject()[name] = c["found"]?.DeepClone();
            }
            p12["pinned"] = pinned;
            p12["conflicts"] = new JsonArray();
            return new JsonObject { ["p12"] = p12 };
        }
        if (action == "readBack")
        {
            var rows = new JsonArray();
            Dictionary<string, IReadOnlyDictionary<string, string>> now = [];
            try { foreach (var c in Blocks(Placement.Cells(Spec(inp, p4, q)))) now[c.Name] = c.Values; } catch (ArgumentException) { }
            foreach (var (cell, was) in written)
            {
                var r = Designer.Host(id, new JsonObject { ["call"] = "cell", ["action"] = "read", ["cell"] = cell });
                if ((string?)r["error"] is { } err) { messages.Add(Designer.Msg("warning", err)); continue; }
                foreach (var (k, v) in r["values"]!.AsObject())
                    if (was![k] is { } w && (string?)w != (string?)v)
                        rows.Add(new JsonObject { ["cell"] = cell, ["name"] = k, ["expected"] = w.DeepClone(), ["found"] = v?.DeepClone(),
                            ["value"] = now.GetValueOrDefault(cell)?.GetValueOrDefault(k) ?? (string?)w });
            }
            p12["conflicts"] = rows;
            messages.Add(Designer.Msg("info", rows.Count == 0 ? "The schematic holds what the tool wrote." : $"{rows.Count} values differ in the schematic."));
            return new JsonObject { ["p12"] = p12 };
        }

        // update / useTool: one cell call per cell, each one write after one restore point
        bool force = action == "useTool";
        var todo = force
            ? conflicts.OfType<JsonObject>().Select(c => ((string)c["cell"]!, (string)c["name"]!, (string?)c["expected"] ?? "", (string)c["value"]!)).ToList()
            : Changes(inp, p4, q, p12).Where(c => c.Name != "(cell)").Select(c => (c.Cell, c.Name, c.Was, c.Now)).ToList();
        var pinnedNow = p12["pinned"] as JsonObject;
        if (!force) todo = [.. todo.Where(t => pinnedNow?[t.Item1]?[t.Item2] is null)];
        var newConflicts = new JsonArray();
        int applied = 0;
        foreach (var group in todo.GroupBy(t => t.Item1))
        {
            var changes = new JsonArray([.. group.Select(t => (JsonNode)new JsonObject
            { ["name"] = t.Item2, ["expected"] = t.Item3, ["value"] = t.Item4, ["force"] = force })]);
            var r = Designer.Host(id, new JsonObject { ["call"] = "cell", ["action"] = "update", ["cell"] = group.Key, ["changes"] = changes });
            if ((string?)r["error"] is { } err) { messages.Add(Designer.Msg("error", err)); continue; }
            foreach (var a in r["applied"]!.AsArray())
            {
                ((JsonObject)written[group.Key]!)[(string)a!] = group.First(t => t.Item2 == (string)a!).Item4;
                applied++;
            }
            foreach (var c in r["conflicts"]!.AsArray().OfType<JsonObject>())
            {
                var row = (JsonObject)c.DeepClone();
                row["cell"] = group.Key;
                newConflicts.Add(row);
            }
        }
        p12["conflicts"] = newConflicts;
        messages.Add(Designer.Msg(newConflicts.Count > 0 ? "warning" : "info",
            $"{applied} values updated" + (newConflicts.Count > 0 ? $"; {newConflicts.Count} changed by hand, kept." : ".")));
        return new JsonObject { ["p12"] = p12 };
    }

    private static readonly Dictionary<string, (string Kind, string? Analysis)> Benches = new()
    {
        ["Drive-up"] = ("driveup", "SWF"), ["Device check"] = ("device", "SWF"), ["Map"] = ("map", null),
        ["Stability"] = ("stab", null), ["Modulated"] = ("env", null),
    };

    /// <summary>The Run button (R-doh12-3): the chosen bench of the design as Place would write it now, staged and run
    /// by circuitRF through the simulate host call, with the action's progress and Stop; never from an update. The
    /// summary is kept in the state, so the table stays until the next run.</summary>
    private static JsonObject? Run(JsonNode? id, Inputs inp, Phase4 p4, Phase4In q, JsonNode? state, JsonArray messages)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Run works inside circuitRF.")); return null; }
        var (kind, analysis) = Benches.GetValueOrDefault(inp.Bench, ("driveup", "SWF"));
        IReadOnlyList<PlacedCell> cells;
        try { cells = Placement.Cells(Spec(inp, p4, q)); }
        catch (ArgumentException e) { messages.Add(Designer.Msg("warning", e.Message)); return null; }
        if (cells.FirstOrDefault(c => c.Name == $"{Name(inp)}_{kind}") is not { } bench)
        {
            messages.Add(Designer.Msg("warning", kind == "env" ? "Modulated needs the splitter: Design input first." : $"No {inp.Bench} bench."));
            return null;
        }
        string file = Path.Combine(Designer.Staging, bench.Name + ".cnl");
        File.WriteAllText(file, bench.Cnl);
        var call = new JsonObject { ["call"] = "simulate", ["cnl"] = Path.GetFileName(file) };
        if (analysis is not null) call["analysis"] = analysis;
        var reply = Designer.Host(id, call);
        if ((string?)reply["error"] is { } err) { messages.Add(Designer.Msg("error", $"{inp.Bench}: {err}")); return null; }
        string result = (string)reply["result"]!;
        var npy = new Npy(Path.IsPathRooted(result) ? result : Path.Combine(Designer.Staging, result));
        var rows = new JsonArray();
        string[] head;
        if (kind == "stab")
        {
            head = ["", "min", "at GHz"];
            var (k, _) = npy.Reals("K_");
            var (mu, _) = npy.Reals("mu_");
            var f = Evaluator.Linspace(0.05 * p4.Design.Centre, 3 * p4.Design.Centre, k.Length);
            foreach (var (label, v) in new[] { ("K", k), ("μ", mu) })
            {
                int at = Array.IndexOf(v, v.Min());
                rows.Add(new JsonArray(label, F(v[at], "0.###"), F(f[at] / 1e9, "0.###")));
            }
        }
        else
        {
            var (pw, shape) = npy.Reals("Pout_W");
            var (eff, _) = npy.Reals("Eff");
            int inner = shape.Length > 0 ? shape[^1] : 1, outer = Math.Max(1, pw.Length / Math.Max(1, inner));
            bool two = q.Split is null;
            head = kind switch
            {
                "env" => ["", "Pout W", "η %"],
                "device" => ["GHz", "Main R Ω", "Main X Ω", "Peak R Ω", "Peak X Ω"],
                "map" => [two ? "Δφ °, ΔVg V" : "ΔVg V", "Peak W", "η peak %", "η back-off %"],
                _ => ["GHz", "Peak W", "η peak %", "η back-off %"],
            };
            if (kind == "env") rows.Add(new JsonArray("Average", F(pw[0], "0.#"), F(100 * eff[0], "0.#")));
            else if (kind == "device")
            {
                // the load each device's current generator sees at full drive, per frequency
                var gen = new[] { "Rgen_main", "Xgen_main", "Rgen_peak", "Xgen_peak" }.Select(n => npy.Reals(n).Values).ToArray();
                var fs = Evaluator.Linspace(p4.Spec.Low, p4.Spec.High, outer);
                for (int r = 0; r < outer; r++)
                    rows.Add(new JsonArray([F(fs[r] / 1e9, "0.###"), .. gen.Select(g => (JsonNode)F(g[r * inner + inner - 1], "0.0"))]));
            }
            else
            {
                var fs = Evaluator.Linspace(p4.Spec.Low, p4.Spec.High, 5);
                double lambda = TwoWay.Lambda(inp.OboDb);
                for (int r = 0; r < outer; r++)
                {
                    var P = pw.Skip(r * inner).Take(inner).ToArray();
                    var E = eff.Skip(r * inner).Take(inner).ToArray();
                    int top = Array.IndexOf(P, P.Max());
                    double want = P[top] / lambda;
                    int bo = Enumerable.Range(0, inner).MinBy(i => Math.Abs(P[i] - want));
                    string map = (two ? $"{F(-20 + 10 * (r / 5), "0")}, " : "") + F(-0.4 + 0.2 * (r % 5), "0.0");
                    rows.Add(new JsonArray(kind == "map" ? map : F((outer == fs.Length ? fs[r] : p4.Design.Centre) / 1e9, "0.###"),
                        F(P[top], "0"), F(100 * E[top], "0.#"), F(100 * E[bo], "0.#")));
                }
            }
        }
        messages.Add(Designer.Msg("info", $"{inp.Bench} run by circuitRF ({bench.Name})."));
        head[0] = head[0].Length == 0 ? inp.Bench : $"{inp.Bench}, {head[0]}";
        return new JsonObject { ["run12"] = new JsonObject { ["head"] = new JsonArray([.. head.Select(h => (JsonNode)h)]), ["rows"] = rows } };
    }

    public static void Readouts(Inputs inp, Phase4 p4, Phase4In q, JsonNode? state, JsonObject ro, JsonObject steps)
    {
        RunTable(state, ro);
        if (state?["p12"] is not JsonObject p12)
        {
            ro["placeInfo"] = "Not placed. Place in workspace writes the cells.";
            ro["conflicts"] = Designer.Table(["Cell", "Value", "Tool wrote", "Schematic", "Tool now"], ["", "", "", "", ""], []);
            steps["circuit"] = "notStarted";
            return;
        }
        var changes = Changes(inp, p4, q, p12);
        var conflicts = (p12["conflicts"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        int pinned = (p12["pinned"] as JsonObject)?.Sum(c => c.Value!.AsObject().Count) ?? 0;
        ro["placeInfo"] = $"Placed as {(string?)p12["name"]}. " + (changes.Count == 0 ? "Up to date." : $"Out of date: {changes.Count} values.")
            + (pinned > 0 ? $" {pinned} pinned." : "") + $"\nLevel 1; {Drives(q)}.";
        ro["conflicts"] = Designer.Table(["Cell", "Value", "Tool wrote", "Schematic", "Tool now"], ["", "", "", "", ""],
            [.. conflicts.Select(c => new[] { (string)c["cell"]!, (string)c["name"]!, (string?)c["expected"] ?? "", (string?)c["found"] ?? "missing", (string?)c["value"] ?? "" })]);
        steps["circuit"] = conflicts.Count > 0 || changes.Count > 0 ? "attention" : "done";
    }

    private static void RunTable(JsonNode? state, JsonObject ro)
    {
        if (state?["run12"] is not JsonObject run) { ro["runInfo"] = Designer.Table(["", ""], ["", ""], []); return; }
        var head = run["head"]!.AsArray().Select(h => (string)h!).ToArray();
        ro["runInfo"] = Designer.Table(head, [.. head.Select(_ => "")],
            [.. run["rows"]!.AsArray().Select(r => r!.AsArray().Select(c => (string)c!).ToArray())]);
    }
}
