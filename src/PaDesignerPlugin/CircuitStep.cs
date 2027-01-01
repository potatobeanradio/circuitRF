// Phase 5 (DOH-12, §9.1): Place writes the design as cells — a block for each device, input and output network, the
// combiner and the bias, the amplifier around them and the drive-up bench — and Update Schematic changes the named values
// the tool wrote there (X7), listing a value changed by hand as a conflict and keeping it (D-8).
using System.Globalization;
using System.Text.Json.Nodes;
using CircuitRF.PaDesign;

namespace CircuitRF.PaDesign.Plugin;

internal static class CircuitStep
{
    private static string F(double v, string fmt) => v.ToString(fmt, CultureInfo.InvariantCulture);

    /// <summary>The design Place writes: the Input step's design applied to the phase-4 output, through its splitter when
    /// the Input step designed one (an ideal transformer to each gate's source resistance, assumed), else as two
    /// drives, each gate with its own source as the evaluator drives it.</summary>
    public static PlaceSpec Spec(Inputs inp, Phase4 p4, Phase4In q)
    {
        var problem = q.Designed is { } ds ? InputDesign.Apply(q.Matched, ds.Vars) : q.Matched;
        var split = inp.TwoInputs || inp.OnePath ? null : q.Split?.Design;
        SplitterDesign? packagedSplit = null;
        // packaged (DOH-13): the input was matched through the product's gate path; the bare amplifier is placed from the
        // lumped network, and the evaluator's packaged model is kept for the packaged bench
        PaProblem? packaged = null;
        if (q.Package is not null && q.BareNetwork is { } bare)
        {
            (packaged, packagedSplit) = (problem, split);
            if (q.Tuned is { } td) (packaged, packagedSplit) = (td.Apply(problem), inp.TwoInputs || inp.OnePath ? null : td.Split(inp, p4.Spec).Design);
            problem = problem with { Network = bare };
            // the bare amplifier beside it: matched to the bare gate, its own splitter
            if (q.Bare is { Designed: { } bd } own) { problem = InputDesign.Apply(own.Matched, bd.Vars); split = inp.TwoInputs ? null : own.Split?.Design; }
        }
        return new PlaceSpec
        {
            Name = Name(inp), Problem = problem, Output = p4.Design, Packaged = packaged, Dies = [.. inp.Paths.Select(q => q.Dies)],
            Frequencies = Evaluator.Linspace(p4.Spec.Low, p4.Spec.High, 5), Drives = Evaluator.Linspace(0.1, 1, 19),
            Splitter = split, PackagedSplitter = packagedSplit, Driver = DriverStep.Placed(inp, p4, q),
            // the scoreboard's two goals: peak power within its tolerance, efficiency at the back-off above the floor
            Goals = new OptimizeGoals(inp.PeakPower * Math.Pow(10, -inp.TolDb / 10), inp.Floor / 100),
            // L3 and L4 (DOH-15) at the specified average output power
            Models = ModelStep.Placed(inp, p4.Design.Main.Mm, p4.Design.Paths[^1].Mm),
            DieTempC = inp.DieTempC, DieTemps = inp.DieTemps,
            Dpd = new DpdBench(10 * Math.Log10(inp.AveragePower * 1000), inp.DpdIter, inp.DpdModel, Cfr(inp)) { Carrier = new NrCarrier(inp.CarrierMHz), Learning = inp.DpdLearn },
        };
    }

    /// <summary>The peak to average ratio the DPD holds its signal to: typed, or 1 dB under the peak power, since at it a predistorter has nothing left to
    /// correct with.</summary>
    private static double Cfr(Inputs inp) => inp.DpdCfr > 0 ? Math.Round(inp.DpdCfr, 2) : Math.Round(Math.Clamp(10 * Math.Log10(inp.PeakPower / inp.AveragePower) - 1, 4, 8), 1);

    private static string Drives(Inputs inp, Phase4In q) => inp.OnePath ? "one input at 50 Ω, ideal transformer to the gate (assumed)" : inp.TwoInputs || q.Split is null
        ? "two drives" : "through the splitter, ideal transformer to each gate (assumed)";

    public static string Name(Inputs inp) => string.IsNullOrWhiteSpace(inp.PlaceName) ? inp.OnePath ? "Amplifier" : "Doherty" : inp.PlaceName.Trim();

    /// <summary>Cells whose values Update Schematic keeps in step: the blocks (the amplifier and bench hold the designer's
    /// own choices once placed).</summary>
    private static IEnumerable<PlacedCell> Blocks(IReadOnlyList<PlacedCell> cells) => cells.Where(c => c.Role == "block");

    /// <summary>The <c>placed</c> answer: each cell's netlist staged, leaves first, and the state recording what was written.</summary>
    public static JsonObject Commit(JsonNode? id, Inputs inp, Heavy h, Phase4 p4, Phase4In q, JsonNode? state, string staging)
    {
        var placed = new JsonObject { ["type"] = "placed", ["id"] = id?.DeepClone() };
        IReadOnlyList<PlacedCell> cells;
        var notes = new JsonArray();
        JsonObject? drawn = null, floor = null;
        bool alone = false;
        try
        {
            var spec = Spec(inp, p4, q);
            cells = Placement.Cells(spec);
            // packaged (§8.10): the dies, capacitors, package and wires as one product cell, placed by circuitRF in the package's frame
            var planned = !ModuleStep.On(inp) && inp.Package.Trim().Length > 0 ? Networks.PackagedPlan(inp, h, id) : null;
            if (DieStep.On(inp))
            {
                var (made, at) = DieStep.Cells(inp, p4, spec, id, state, notes);
                // a die on fitted models is whole by itself: the same amplifier on level-1 devices and ideal lines beside it would be another design
                alone = spec.Models is not null;
                cells = alone ? made : [.. cells, .. made];
                floor = at;
                notes.Add(Designer.Msg("info", $"The die is {PaDie.Name(Name(inp))}, on its supplies in {PaDie.Name(Name(inp))}amp."));
            }
            if (ModuleStep.On(inp))
            {
                var made = EmStep.ModuleCells(inp, p4, spec, staging);
                drawn = EmStep.DrawnModule(made, Name(inp));
                // on the 3D result, once there is one of the module as it is now
                cells = [.. made, .. EmStep.PlacedModule(inp, p4, made, new JsonObject { ["em3d"] = state?["em3d"]?.DeepClone(), ["p12"] = new JsonObject { ["folder"] = (string?)state?["p12"]?["folder"] ?? Name(inp), ["drawn"] = drawn.DeepClone() } })];
                foreach (string say in made.SelectMany(c => c.Notes)) notes.Add(Designer.Msg("warning", say));
                notes.Add(Designer.Msg("info", $"The module is {PaModule.Product(Name(inp))}, on its supplies in {PaModule.Product(Name(inp))}amp; {PaModule.Final(Name(inp))} is the same without the driver."));
            }
            else if (inp.Package.Trim().Length > 0 && planned is null)
                notes.Add(Designer.Msg("warning", $"Nothing placed in {inp.Package.Trim()}: it needs a gate lead and a drain lead for each device."));
            if (planned is { } plan)
            {
                if (TuneStep.Stale(inp, p4, state)) notes.Add(Designer.Msg("warning", "The design changed since Tune on model: placed with the level-1 input. Tune again."));
                else if (TuneStep.FromOther(inp, p4, state)) notes.Add(Designer.Msg("warning", "Input and board kept from other wires or values. Tune again to design for these."));
                else if (TuneStep.FromOtherHeat(inp, p4, state)) notes.Add(Designer.Msg("info", "Input and board kept from Tune at other die temperatures."));
                else if (TuneStep.TunedGate(inp, p4, state) is { } gate) notes.Add(Designer.Msg("info", $"Input and board kept from Tune at a {(inp.OnePath ? "" : "peaking ")}gate of {gate} V."));
                // a board that Design board refuses is left out, and the packaged amplifier on its ideal lines placed all the same
                var start = Networks.Start(inp, p4, spec, state);
                string? refused = start is null ? null : BoardStep.Refusal(start, inp);
                if (refused is not null) notes.Add(Designer.Msg("warning", $"No board placed. {refused}"));
                else if (start is not null && state?["board"] is null) notes.Add(Designer.Msg("info", "The board is as cut, not trimmed: press Design board."));
                else if (BoardStep.Stale(start, spec.PackagedSplitter, state)) notes.Add(Designer.Msg("warning", "The design changed since Design board: the board is placed as cut, not trimmed. Design board again."));
                if (plan.Misfit is { } misfit) notes.Add(Designer.Msg("warning", $"Packaged: {misfit}."));
                var pkgCells = PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, plan, spec, staging));
                if (ShieldStep.Refusal(pkgCells) is { } low) throw new ArgumentException(low);
                drawn = EmStep.Drawn(pkgCells, Name(inp));
                // on the 3D results, once there are some of the design as it is now
                var onEm = EmStep.Placed(inp, p4, pkgCells, new JsonObject { ["em3d"] = state?["em3d"]?.DeepClone(), ["p12"] = new JsonObject { ["folder"] = (string?)state?["p12"]?["folder"] ?? Name(inp), ["drawn"] = drawn.DeepClone() } });
                cells = [.. cells, .. pkgCells, .. onEm];
                foreach (string say in pkgCells.SelectMany(c => c.Notes)) notes.Add(Designer.Msg("warning", say));
                notes.Add(Designer.Msg("info", $"{(plan.Frame.Laminate ? "On a laminate" : "Packaged")} as {pkgCells.First(c => c.Role == "product").Name}, wired in {pkgCells.First(c => c.Role == "amplifier").Name}, in {plan.Frame.Type}: {DieTechnology.Of(inp, null).Said}, {(plan.Frame.Laminate ? "a short line at each device; the laminate, its pinout and what else goes on it are yours to finish" : $"board lines as wide as the leads' lands, {(string?)JsonNode.Parse(pkgCells.First(c => c.Role == "product").Derive ?? "{}")?["ports3d"] ?? inp.PortKind} ports in 3D")}; "
                    + (q.Package is null ? "input match to the bare gate (Design input again to match through the package)." : $"input matched through the package; the bare amplifier {spec.Name} is matched to the bare gate.")));
            }
        }
        catch (ArgumentException e)
        {
            placed["cells"] = new JsonArray();
            placed["messages"] = new JsonArray(Designer.Msg("error", e.Message));
            return placed;
        }
        // a load-pull's benches, of the design as it is
        cells = [.. cells, .. LoadPullStep.Placed(inp, h, p4, id, state)];
        var list = new JsonArray();
        foreach (var c in cells)
        {
            string file = Path.Combine(staging, c.Name + ".cnl");
            File.WriteAllText(file, c.Cnl);
            var files = new JsonArray(c.Name + ".cnl");
            foreach (var (fname, text) in c.Files) { File.WriteAllText(Path.Combine(staging, fname), text); files.Add(fname); }
            var entry = new JsonObject { ["name"] = c.Name, ["files"] = files };
            if (c.Derive is { } derive) entry["derive"] = JsonNode.Parse(derive);
            string tech = c.Role == "emdie" ? EmStep.ModuleDieTech : c.Role == "em" && ModuleStep.On(inp) ? EmStep.ModuleTech : c.Role is "die" or "part" ? DieTechnology.Of(inp, null).Ref : c.Role is "product" or "variant" or "onem" or "chips" && Laminate.Is(inp.Package) ? Laminate.Ref(inp) : inp.PcbTech;
            if (tech.Length > 0) entry["technology"] = tech;
            if (c.Arrange is { } arrange) entry["arrange"] = JsonNode.Parse(arrange);
            list.Add(entry);
        }
        placed["cells"] = list;
        placed["folder"] = Name(inp);           // all of them in one folder, named as the amplifier
        placed["nameParam"] = "placeName";
        notes.Insert(0, Designer.Msg("info", alone ? $"Placed {cells.Count} cells. Open {PaDie.Name(Name(inp))}_driveup to simulate." :
            $"Placed {cells.Count} cells; {(Path.GetFileName(ModelStep.Placed(inp, 1, 1)?[0].File) is { } used ? $"{used} in the package, level-1 devices beside it" : "level-1 devices")}, {Drives(inp, q)}. Open {(DieStep.On(inp) ? PaDie.Name(Name(inp)) : Name(inp))}_driveup to simulate."));
        if (Designer.Workspace is { } ws && EmStep.Left3d(Path.Combine(ws, Name(inp)), cells.Select(c => c.Name)) is { Length: > 0 } left)
            notes.Add(Designer.Msg("warning", $"Of an earlier design, not of this one: {string.Join(", ", left)}. Run 3D EM, then Place."));
        placed["messages"] = notes;
        var merged = state is JsonObject old ? (JsonObject)old.DeepClone() : new JsonObject();
        merged["p12"] = new JsonObject { ["name"] = Name(inp), ["folder"] = Name(inp), ["written"] = Written(Blocks(cells)), ["conflicts"] = new JsonArray(), ["drawn"] = drawn };
        if (DieStep.On(inp) && MountStep.Made(inp, p4, Spec(inp, p4, q), id) is { } mounted) merged["p12"]!["mount"] = mounted;
        if (floor is not null) merged["floor"] = floor;
        if (ShieldStep.On(inp)) merged["p12"]!["shield"] = inp.ShieldHeight;
        placed["state"] = merged;
        return placed;
    }

    /// <summary>A placed cell's path in the workspace: in the folder it was placed in, or the workspace itself for a design placed before there was one.</summary>
    private static string At(JsonObject p12, string cell) => (string?)p12["folder"] is { Length: > 0 } folder ? $"{folder}/{cell}" : cell;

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
        if (p12["written"] is not JsonObject { Count: > 0 } written) return list;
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
        if (action == "runDpd") return Run(id, inp, p4, q, state, messages, "DPD");
        if (action == "runAverage") return AverageStep.Run(id, inp, p4, q, state, messages);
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
            Designer.Say("Reading the values back from the placed schematics");
            var rows = new JsonArray();
            Dictionary<string, IReadOnlyDictionary<string, string>> now = [];
            try { foreach (var c in Blocks(Placement.Cells(Spec(inp, p4, q)))) now[c.Name] = c.Values; } catch (ArgumentException) { }
            foreach (var (cell, was) in written)
            {
                var r = Designer.Host(id, new JsonObject { ["call"] = "cell", ["action"] = "read", ["cell"] = At(p12, cell) });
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

        Designer.Say("Writing the new values into the placed schematics");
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
            var r = Designer.Host(id, new JsonObject { ["call"] = "cell", ["action"] = "update", ["cell"] = At(p12, group.Key), ["changes"] = changes });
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
        ["Drive-up"] = ("driveup", "SWF"), ["Device check"] = ("device", "SWF"), ["Map"] = ("map", "SWP"),
        ["Stability"] = ("stab", null), ["Modulated"] = ("env", null), ["Packaged"] = ("pkg_driveup", "SWF"),
        ["Bias sweep"] = ("idq", "SWB"), ["Lineup"] = ("lineup", "SWF"), ["DPD"] = ("dpd", "DPD1"),
    };

    /// <summary>The Run button (R-doh12-3): the chosen bench of the design as Place would write it now, staged and run
    /// by circuitRF through the simulate host call, with the action's progress and Stop; never from an update. The
    /// summary is kept in the state, so the table stays until the next run.</summary>
    private static JsonObject? Run(JsonNode? id, Inputs inp, Phase4 p4, Phase4In q, JsonNode? state, JsonArray messages, string? benchName = null)
    {
        if (Designer.Host is null || Designer.Staging is null) { messages.Add(Designer.Msg("error", "Run works inside circuitRF.")); return null; }
        string benchChoice = benchName ?? inp.Bench;
        var (kind, analysis) = Benches.GetValueOrDefault(benchChoice, ("driveup", "SWF"));
        IReadOnlyList<PlacedCell> cells;
        var spec = Spec(inp, p4, q);
        try
        {
            // on its board, the correction is asked at the band's two edges and its middle
            double[] asked = inp.DpdAt == "Centre" ? [(p4.Spec.Low + p4.Spec.High) / 2] : [p4.Spec.Low, (p4.Spec.Low + p4.Spec.High) / 2, p4.Spec.High];
            var module = ModuleStep.On(inp) ? ModuleStep.Cells(inp, spec) : null;
            if (kind == "dpd")
            {
                var own = module ?? (spec.Packaged is not null && Networks.PackagedPlan(inp, Designer.HeavyNow!, id) is { } on ? PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, on, spec)) : []);
                EmStep.Solves? solves = null;
                if (inp.DpdEm && (solves = Solved(inp, p4, spec, own, state, messages)) is null) return null;
                if (own.FirstOrDefault(c => module is null ? c.Name.EndsWith("_board_dpd", StringComparison.Ordinal) : c.Name == PaModule.Product(Name(inp)) + "_dpd") is { } corrected)
                {
                    var (stands, missing) = PlacedBench.Read(id, state, PlacedDpd(inp, corrected.Name, solves), corrected.Cnl, solves);
                    if (stands is not null) return DpdBand(id, inp, spec, corrected, stands, asked, messages, state, solves);
                    messages.Add(Designer.Msg("error", missing!));
                    return null;
                }
            }
            cells = Placement.Cells(spec);
            if (kind == "pkg_driveup" && module is not null)
                cells = [module.First(c => c.Name == PaModule.Product(Name(inp)) + "_driveup") with { Name = $"{Name(inp)}_{kind}" }];
            else if (kind == "pkg_driveup")
            {
                if (spec.Packaged is null || Networks.PackagedPlan(inp, Designer.HeavyNow!, id) is not { } plan)
                {
                    messages.Add(Designer.Msg("warning", "Packaged needs a package type and Design input."));
                    return null;
                }
                cells = PackagedPlacement.Cells(Networks.Packaged(inp, p4, state, plan, spec));
                spec = spec with { Problem = spec.Packaged, Splitter = spec.PackagedSplitter };
            }
        }
        catch (ArgumentException e) { messages.Add(Designer.Msg("warning", e.Message)); return null; }
        if (kind == "pkg_driveup") spec = spec with { Drives = Placement.BenchDrives };
        JsonObject? extra = null;
        if (cells.FirstOrDefault(c => c.Name == $"{Name(inp)}_{kind}") is not { } bench)
        {
            messages.Add(Designer.Msg("warning", kind switch
            {
                "env" or "dpd" => inp.OnePath ? $"{benchChoice}: Design input first." : $"{benchChoice} needs the splitter: Design input first.",
                "lineup" => inp.OnePath ? "Lineup needs a driver (Stages: with driver)." : "Lineup needs a driver (Stages: with driver) and the splitter.",
                _ => $"No {benchChoice} bench.",
            }));
            return null;
        }
        Designer.Say($"Simulating {benchChoice}: {kind switch
        {
            "driveup" or "pkg_driveup" => "power, efficiency and gain over drive", "device" => "the load each device sees",
            "map" => "peaking bias against input split", "idq" => "gain at several quiescent currents", "stab" => "K and μ over frequency", "env" => "the modulated signal",
            "lineup" => "driver and final over drive", "dpd" => "linearity and ACLR, corrected", _ => bench.Name,
        }}");
        if (Simulated(id, inp, bench, analysis, benchChoice, messages) is not { } npy) return null;
        if (kind == "dpd") return Dpd(inp, spec, npy, bench.Name, messages);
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
            head = kind switch
            {
                "env" => ["", "Pout W", "η %"],
                "device" => ["GHz", .. inp.Paths.SelectMany(q => new[] { "R", "X" }.Select(z => $"{char.ToUpperInvariant(q.Path.Tag[0]) + q.Path.Tag[1..]} {z} Ω"))],
                "idq" => ["IDQ mA", "Gain dB", "At average", "At peak", "Peak W", "IM3 dBc, average"],
                "map" => ["HB / ev: split, Δφ °", "best ΔVg V", "avg η %", "AM-AM dB", "AM-PM °"],
                "lineup" => ["HB / ev: GHz", "Pout W", "η %", "Zt Ω", "Zt VSWR", "worst ΔP %"],
                _ => ["HB / ev: GHz", "Peak W", "η peak %", "η back-off %", "worst ΔP %"],
            };
            if (kind == "env") rows.Add(new JsonArray("Average", F(pw[0], "0.#"), F(100 * eff[0], "0.#")));
            else if (kind == "device")
            {
                // the load each device's current generator sees at full drive, per frequency
                var gen = inp.Paths.SelectMany(q => new[] { "Rgen_", "Xgen_" }.Select(z => z + q.Path.Tag)).Select(n => npy.Reals(n).Values).ToArray();
                var fs = Evaluator.Linspace(p4.Spec.Low, p4.Spec.High, outer);
                for (int r = 0; r < outer; r++)
                    rows.Add(new JsonArray([F(fs[r] / 1e9, "0.###"), .. gen.Select(g => (JsonNode)F(g[r * inner + inner - 1], "0.0"))]));
            }
            else if (kind == "idq") extra = Bias(id, inp, cells, npy, rows, messages);
            else if (kind == "map") extra = Map(inp, spec, npy, rows);
            else if (kind == "lineup") Lineup(inp, p4, q, spec, npy, rows, messages);
            else extra = DriveUp(inp, spec, q, npy, rows);
        }
        messages.Add(Designer.Msg("info", $"{benchChoice} run by circuitRF ({bench.Name})."));
        head[0] = head[0].Length == 0 ? benchChoice : $"{benchChoice}, {head[0]}";
        var run = new JsonObject { ["head"] = new JsonArray([.. head.Select(h => (JsonNode)h)]), ["rows"] = rows };
        if (extra is not null) run[kind] = extra;
        // the other bench's curves stay until that bench runs again
        if (state?["run12"] is JsonObject last)
            foreach (string other in new[] { "driveup", "map", "idq" })
                if (other != kind && last[other] is { } keep) run[other] = keep.DeepClone();
        return new JsonObject { ["run12"] = run };
    }

    /// <summary>A bench staged and simulated by circuitRF; null with its message when it did not run.</summary>
    private static Npy? Simulated(JsonNode? id, Inputs inp, PlacedCell bench, string? analysis, string said, JsonArray messages)
    {
        string file = Path.Combine(Designer.Staging!, bench.Name + ".cnl");
        File.WriteAllText(file, bench.Cnl);
        var call = new JsonObject { ["call"] = "simulate", ["cnl"] = Path.GetFileName(file) };
        if (analysis is not null) call["analysis"] = analysis;
        if (inp.PcbTech.Length > 0) call["technology"] = inp.PcbTech;
        var reply = Designer.Host!(id, call);
        if ((string?)reply["error"] is { } err) { messages.Add(Designer.Msg("error", $"{said}: {err}")); return null; }
        string result = (string)reply["result"]!;
        return new Npy(Path.IsPathRooted(result) ? result : Path.Combine(Designer.Staging!, result));
    }

    /// <summary>The bias sweep: at each quiescent current the gain over drive, and from two tones the third-order products at the average power.</summary>
    private static JsonObject Bias(JsonNode? id, Inputs inp, IReadOnlyList<PlacedCell> cells, Npy one, JsonArray rows, JsonArray messages)
    {
        Designer.Say("Simulating Bias sweep: two tones");
        var two = cells.FirstOrDefault(c => c.Name == $"{Name(inp)}_im3") is { } tones ? Simulated(id, inp, tones, "SWB", "Two tones", messages) : null;
        var (gain, shape) = one.Reals("Gain_dB");
        double[] dbm = one.Reals("Pout_dBm").Values, dc = one.Reals("Pdc_W").Values;
        double[] im3 = two is null ? [] : [.. two.Reals("IM3L_dBc").Values.Zip(two.Reals("IM3U_dBc").Values, Math.Max)], at = two?.Reals("Pout_dBm").Values ?? [];
        int n = shape[^1], count = gain.Length / n, m = im3.Length / count;
        double avg = 10 * Math.Log10(inp.AveragePower * 1000);
        var curves = new JsonArray();
        for (int k = 0; k < count; k++)
        {
            double[] x = dbm[(k * n)..((k + 1) * n)], y = gain[(k * n)..((k + 1) * n)];
            // the supply's power at next to no drive is the quiescent current's
            double idq = Quiescent(dc[(k * n)..((k + 1) * n)], x) / inp.First.Vdd * 1000;
            double[] tx = m > 0 ? at[(k * m)..((k + 1) * m)] : [], ty = m > 0 ? im3[(k * m)..((k + 1) * m)] : [];
            rows.Add(new JsonArray(F(idq, "0"), F(y[0], "0.0"), F(Read(x, y, avg), "0.0"), F(y[^1], "0.0"), F(Math.Pow(10, x.Max() / 10 - 3), "0"), m > 0 ? F(Read(tx, ty, avg), "0.0") : "—"));
            curves.Add(new JsonObject { ["idq"] = idq, ["pout"] = Numbers(x), ["gain"] = Numbers(y), ["tones"] = Numbers(tx), ["im3"] = Numbers(ty) });
        }
        return new JsonObject { ["curves"] = curves };
        static JsonArray Numbers(double[] v) => [.. v.Select(q => (JsonNode)(double.IsFinite(q) ? Math.Round(q, 4) : 0))];
        // along the drive, where the output first passes the power
        static double Read(double[] x, double[] y, double want)
        {
            for (int i = 1; i < x.Length; i++) if (x[i] >= want && x[i - 1] < want) return y[i - 1] + (want - x[i - 1]) / (x[i] - x[i - 1]) * (y[i] - y[i - 1]);
            return x.Length == 0 ? double.NaN : want <= x[0] ? y[0] : double.NaN;
        }
        // straight back to no output from the two lowest drives, along the output's amplitude
        static double Quiescent(double[] pdc, double[] dbm)
        {
            double a0 = Math.Pow(10, dbm[0] / 20), a1 = Math.Pow(10, dbm[1] / 20);
            return Math.Max(0, pdc[0] - (pdc[1] - pdc[0]) / (a1 * a1 - a0 * a0) * a0 * a0);
        }
    }

    /// <summary>The 3D EM solves of the design as it stands; null once a message has said what to press for them.</summary>
    internal static EmStep.Solves? Solved(Inputs inp, Phase4 p4, PlaceSpec spec, IReadOnlyList<PlacedCell> cells, JsonNode? state, JsonArray messages)
    {
        var (on, why) = EmStep.Ready(inp, p4, spec, cells, state);
        if (why is not null) messages.Add(Designer.Msg("error", why));
        return on;
    }

    /// <summary>The placed cell of a bench: its own, or the one that stands on the 3D EM result.</summary>
    internal static string PlacedDpd(Inputs inp, string cell, EmStep.Solves? on)
        => on is null ? cell : ModuleStep.On(inp) ? cell.Replace("_dpd", "_em_dpd") : Name(inp) + "_em_dpd";

    /// <summary>The DPD runs of a design, on its 3D EM solves (kept as <c>run15em</c>) or on its equations (<c>run15</c>); null where there are none of the
    /// design as it is, or of the solves as they are. Each run knows what it was made on, and neither takes the other's place.</summary>
    internal static JsonObject? DpdOf(JsonNode? state, string design, EmStep.Solves? on)
        => state?[on is null ? "run15" : "run15em"] is JsonObject had && (string?)had["design"] == design && (on is null || on.Has((string?)had["solves"]) || DpdRuns(had).Any(r => on.Has((string?)r["solves"]))) ? had : null;

    /// <summary>L3 and L4 (DOH-15): the DPD analysis's two states, no DPD and DPD, at the stated output power, with the
    /// conditions they were run under, kept in the state for the Linearized step, the ledger, the scoreboard and the report.</summary>
    /// <param name="bench">The bench as Place writes it, which is what the run is kept under.</param>
    /// <param name="stands">The placed one, which is what is run.</param>
    /// <param name="on">The 3D EM solves the placed one stands on, instead of on equations.</param>
    internal static JsonObject? DpdBand(JsonNode? id, Inputs inp, PlaceSpec spec, PlacedCell bench, PlacedBench stands, double[] fs, JsonArray messages, JsonNode? state = null, EmStep.Solves? on = null)
    {
        var runs = new JsonArray();
        JsonObject? middle = null;
        var missed = new JsonArray();
        bool force = false;                 // Run Anyway at one frequency is the answer for the rest of the band
        string design = DesignOf(bench.Cnl);
        // the band asked after its middle keeps that run: same amplifier, same signal, same correction
        var last = DpdOf(state, design, on);
        string of = DesignOf(stands.Cnl);
        var before = fs.Length > 1 && (string?)last?["placed"] == of && (on is null || (string?)last?["solves"] == on.Key) && last?["runs"] is JsonArray { Count: 1 } had ? had.OfType<JsonObject>().ToArray() : [];
        for (int i = 0; i < fs.Length; i++)
        {
            Designer.Say($"DPD on {(on is null ? "the board" : "the 3D EM result")}, {F(fs[i] / 1e6, "0")} MHz: {i + 1} of {fs.Length}", (double)i / fs.Length);
            var (cnl, driver) = AverageStep.At(stands.Cnl, fs[i]);
            string how = string.Join('\n', cnl.Split('\n').Where(l => l.StartsWith("MOD_Source:", StringComparison.Ordinal) || l.StartsWith("analysis DPD1 ", StringComparison.Ordinal)));
            if (before.FirstOrDefault(r => Math.Abs((double)r["f"]! - fs[i]) < 1e3 && (string?)r["how"] == how)?.DeepClone() is JsonObject kept)
            {
                if (i == fs.Length / 2) middle = (JsonObject)kept.DeepClone();
                runs.Add(kept);
                continue;
            }
            string stem = $"{bench.Name}_{F(fs[i] / 1e6, "0")}";
            File.WriteAllText(Path.Combine(Designer.Staging!, stem + ".cnl"), cnl);
            var call = new JsonObject { ["call"] = "simulate", ["cnl"] = stem + ".cnl", ["analysis"] = "DPD1" };
            if (inp.PcbTech.Length > 0) call["technology"] = inp.PcbTech;
            if (force) call["force"] = true;
            var reply = Designer.Host!(id, call);
            force |= (bool?)reply["forced"] ?? false;
            if ((string?)reply["error"] is { } err) { messages.Add(Designer.Msg("error", $"DPD at {F(fs[i] / 1e6, "0")} MHz: {err}")); missed.Add(new JsonObject { ["f"] = fs[i], ["why"] = err }); continue; }
            string result = (string)reply["result"]!;
            var npy = new Npy(Path.IsPathRooted(result) ? result : Path.Combine(Designer.Staging!, result));
            var one = (JsonObject)Dpd(inp, spec, npy, stem, messages, fs[i], on)["run15"]!.DeepClone();   // out of the object it came in
            one["how"] = how;
            if (npy.Names.FirstOrDefault(c => c.EndsWith("DpdPeakShort_dB", StringComparison.Ordinal)) is { } held && npy.Reals(held).Values[0] is > 0 and var over)
            {
                one["short"] = over;
                messages.Add(Designer.Msg("warning", $"DPD at {F(fs[i] / 1e6, "0")} MHz: peak power {F(over, "0.0#")} dB short, the signal's peaks held."));
            }
            // each state's own supply currents and channels, for the average performance beside the uncorrected one
            var (sides2, sh) = npy.Reals("ACLR");
            double[] amps = npy.Has("Idc_A") ? npy.Reals("Idc_A").Values : [], crest = npy.Has("PAPR_dB") ? npy.Reals("PAPR_dB").Values : [];
            var states2 = (JsonArray)one["states"]!;
            for (int k = 0; k < states2.Count; k++)
            {
                var st = (JsonObject)states2[k]!;
                int a0 = sides2.Length / sh[0] * k, p0 = amps.Length / states2.Count * k;
                st["aclrLower"] = Finite(sides2[a0 + 1]); st["aclrUpper"] = Finite(sides2[a0 + 2]);
                if (crest.Length >= 4) { st["paprIn"] = Finite(crest[k]); st["paprOut"] = Finite(crest[2 + k]); st["peak"] = Finite((double)st["poutDbm"]! + crest[2 + k]); }
                int own = inp.Paths.Count;
                if (amps.Length >= own * states2.Count) foreach (var (j, q) in inp.Paths.Index()) st[q.Path.Id] = Finite(amps[p0 + j]);
                if (driver && amps.Length >= (own + 1) * states2.Count) st["driver"] = Finite(Math.Abs(amps[p0 + own]));
            }
            if (i == fs.Length / 2) middle = (JsonObject)one.DeepClone();
            // the spectra against the most of either, at offsets from the carrier
            var (psd, shape) = npy.Reals("PSD");
            double[] at = npy.Last("PSD");
            int n = shape[^1];
            double most = psd.Where(double.IsFinite).Max(), centre = Math.Abs(at[n / 2]) > 1e9 ? fs[i] : 0;
            JsonArray Curve(int s) => new([.. Enumerable.Range(0, n).Select(k => (JsonNode)Math.Round(Math.Max(psd[s * n + k] - most, -150), 2))]);
            one["offset"] = new JsonArray([.. at.Select(f => (JsonNode)Math.Round((f - centre) / 1e6, 4))]);
            one["before"] = Curve(0);
            one["after"] = Curve(1);
            if (BasebandOf(npy, BasebandBench.Drains(inp.Paths.Select(q => q.Path))) is { } seen) one["baseband"] = seen;
            // the learning: both adjacent channels, EVM and power of each run, the first without correction
            if (npy.Has("ACPR1LU_iter"))
            {
                double[] sides = npy.Reals("ACPR1LU_iter").Values, evms = npy.Reals("EVM_iter").Values, pouts = npy.Reals("Pout_iter").Values;
                one["iterations"] = new JsonArray([.. Enumerable.Range(0, pouts.Length).Select(k => (JsonNode)new JsonArray(Finite(sides[2 * k]), Finite(sides[2 * k + 1]), Finite(evms[k]), Finite(pouts[k])))]);
            }
            if (npy.Has("PAPR_dB")) one["papr"] = new JsonArray([.. npy.Reals("PAPR_dB").Values.Select(Finite)]);
            runs.Add(one);
        }
        // one that could not be run has said so; what the others gave is kept
        if (runs.Count == 0) return null;
        middle ??= (JsonObject)runs[0]!.DeepClone();
        if (missed.Count > 0) middle["missed"] = missed;
        middle["runs"] = runs;
        (middle["design"], middle["placed"], middle["cell"]) = (design, of, stands.Cell);
        if (stands.Signal) middle["signal"] = true;
        if (stands.Changed is { } edited) { middle["edited"] = edited; messages.Add(Designer.Msg("info", $"DPD run on {stands.Cell}, {edited}.")); }
        middle["on"] = on is null ? EmStep.OnEquations : EmStep.On3dEm;
        if (on is not null) (middle["solves"], middle["wires"]) = (on.Key, on.Wires);
        // the same amplifier's runs with a carrier of another width stay beside this one
        if (last is not null)
        {
            JsonObject[] others = [.. DpdRuns(last).Where(r => (double?)r["channel"] != (double?)middle["channel"]).Select(r => (JsonObject)r.DeepClone())];
            foreach (var o in others) o.Remove("others");
            if (others.Length > 0) middle["others"] = new JsonArray([.. others]);
        }
        return new JsonObject { [on is null ? "run15" : "run15em"] = middle };
    }

    /// <summary>Every DPD run kept in <paramref name="run15"/>, one for each carrier width, the narrowest first; none without a frequency run on the board.</summary>
    internal static JsonObject[] DpdRuns(JsonNode? run15) => [.. new[] { run15 }.Concat(run15?["others"] as JsonArray ?? []).OfType<JsonObject>()
        .Where(r => r["runs"] is JsonArray { Count: > 0 }).OrderBy(r => (double?)r["channel"] ?? 20)];

    private static JsonNode? Finite(double v) => double.IsFinite(v) ? Math.Round(v, 3) : null;

    /// <summary>The amplifier in a DPD bench as a short key, whatever the signal, the correction and the folder: a run belongs to the design it was made on.
    /// Values count to six figures, since the last ones are not the same on every computer. A version made from the other is known by that one's name, as its solves are.</summary>
    public static string DesignOf(string cnl) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join('\n',
        Versions.Plainly(cnl).Split('\n').Where(l => !System.Text.RegularExpressions.Regex.IsMatch(l, @"^(;|analysis|measure|MOD_Source|RFfreq|technology)"))
           .Select(l => System.Text.RegularExpressions.Regex.Replace(l, "File=\"[^\"]*[/\\\\]", "File=\""))
           .Select(l => System.Text.RegularExpressions.Regex.Replace(l, @"(?<![\w.])\d+\.\d{5,}(?:[eE][-+]?\d+)?", m => double.Parse(m.Value, CultureInfo.InvariantCulture).ToString("G6", CultureInfo.InvariantCulture)))))))[..16];

    /// <summary>What the envelope run met round DC with the correction on, |V/I| at each drain over MHz; null where the current said nothing.</summary>
    private static JsonObject? BasebandOf(Npy npy, string[] drains)
    {
        if (npy.Names.FirstOrDefault(n => n == "Zbb" || n.EndsWith(".Zbb", StringComparison.Ordinal)) is not { } cube) return null;
        double[] f = npy.Last(cube);
        var z = npy.Complexes(cube);
        int pads = npy.Rows(cube).Length, states = z.Length / (pads * f.Length);
        int[] keep = [.. Enumerable.Range(0, f.Length).Where(k => Enumerable.Range(0, pads).Any(p => double.IsFinite(z[((states - 1) * pads + p) * f.Length + k].Real)))];
        if (keep.Length == 0) return null;
        var seen = new JsonObject { ["mhz"] = new JsonArray([.. keep.Select(k => (JsonNode)Math.Round(f[k] / 1e6, 4))]) };
        for (int p = 0; p < drains.Length; p++)
            seen[drains[p]] = new JsonArray([.. keep.Select(k => z[((states - 1) * pads + p) * f.Length + k].Magnitude is var m && double.IsFinite(m) ? (JsonNode?)Math.Round(m, 4) : null)]);
        return seen;
    }

    private static JsonObject Dpd(Inputs inp, PlaceSpec spec, Npy npy, string bench, JsonArray messages, double? at = null, EmStep.Solves? em = null)
    {
        string? Name(string cube) => npy.Names.FirstOrDefault(n => n == cube || n.EndsWith("." + cube, StringComparison.Ordinal));
        double[] Vals(string cube) => Name(cube) is { } n ? npy.Reals(n).Values : [];
        var pout = Vals("Pavg_dBm");
        var de = Vals("DE_pct");
        var aclr = Vals("ACLR");
        var evm = Vals("EVM_pct");
        var gain = Vals("Gt_dB");
        int ns = pout.Length;
        var states = new JsonArray();
        for (int k = 0; k < ns; k++)
        {
            // ACLR per state: Pch, ACPR1L, ACPR1U, ACPR2L, ACPR2U of the first carrier
            int a0 = aclr.Length / Math.Max(1, ns) * k;
            double acpr = aclr.Length >= a0 + 3 ? Math.Max(aclr[a0 + 1], aclr[a0 + 2]) : double.NaN;
            double ev = evm.Length >= ns ? evm[evm.Length / ns * k] : double.NaN;
            states.Add(new JsonObject
            {
                ["name"] = k == 0 ? "L3 no DPD" : "L4 DPD", ["poutDbm"] = pout[k], ["de"] = k < de.Length ? de[k] : double.NaN,
                ["acpr1"] = acpr, ["evm"] = ev, ["gain"] = k < gain.Length && double.IsFinite(gain[k]) ? gain[k] : null,
            });
        }
        var d = spec.Dpd!;
        string cond = $"{F((at ?? spec.Problem.Centre) / 1e6, "0")} MHz, {F(d.PoutDbm, "0.0")} dBm; NR {F(d.Carrier.ChannelMHz, "0.#")} MHz 64QAM, {F(d.CfrDb, "0.#")} dB peak to average after CFR\n"
                      + $"{d.Model} K{d.Order} M{d.Memory}, {d.Iterations} iteration{(d.Iterations == 1 ? "" : "s")}, {F(d.Carrier.RecordS * 1e3, "0.##")} ms; {(at is null ? "1 Ω H2 short (assumed)" : "on the board, from its connector")}, on the {em?.Named ?? EmStep.EqModel}";
        messages.Add(Designer.Msg("info", $"DPD run by circuitRF ({bench}){(em is null ? "" : " on 3D EM")}."));
        return new JsonObject { ["run15"] = new JsonObject { ["f"] = at ?? spec.Problem.Centre, ["channel"] = d.Carrier.ChannelMHz, ["states"] = states, ["conditions"] = cond } };
    }

    private static string Pair(double hb, double ev, string fmt) => $"{F(hb, fmt)} / {F(ev, fmt)}";

    private static string Zs(System.Numerics.Complex z) => $"{F(z.Real, "0.00")}{(z.Imaginary < 0 ? "−" : "+")}j{F(Math.Abs(z.Imaginary), "0.00")}";

    /// <summary>The lineup bench (DOH-13): HB over the band and the driver's drive beside the evaluator's lineup with the
    /// same driver and interstage, its loss 0 dB since the placed interstage is lossless. The bench sweeps the driver's
    /// drive past the Doherty's full drive; each row compares at the bench's highest driver drive the evaluator reaches
    /// (the Doherty at full drive or below): the output, the lineup's efficiency, Zt (the driver's load at the contours'
    /// plane), and over every compared drive the worst VSWR between the two Zt and the worst output difference.</summary>
    private static void Lineup(Inputs inp, Phase4 p4, Phase4In q, PlaceSpec spec, Npy npy, JsonArray rows, JsonArray messages)
    {
        if (DriverStep.Compute(inp, p4, q, null, []) is not { Contours: not null } d) return;
        double[] fs = [.. spec.Frequencies];
        var fin = Evaluator.Solve(d.Lineup.Final.Problem, fs, Evaluator.Linspace(0.02, 1, 50));
        var lu = DriverStage.Solve(fin, d.Split, d.Spec, d.Net, 0);
        var (pw, shape) = npy.Reals("Pout_W");
        var pdc = npy.Reals("Pdc_W").Values;
        var (zr, zi) = (npy.Reals("Zt_re").Values, npy.Reals("Zt_im").Values);
        int inner = shape.Length > 0 ? shape[^1] : 1, outer = Math.Min(fs.Length, pw.Length / Math.Max(1, inner));
        double top = Math.Clamp(spec.Driver?.TopDrive ?? 1, 0.05, 1);
        var vn = Evaluator.Linspace(top / 20, top, inner);
        for (int fi = 0; fi < outer; fi++)
        {
            var pts = Enumerable.Range(0, fin.Nx).Select(xi => lu.At(fi, xi)).Where(pt => !pt.DriverLimits).ToArray();
            double worstV = 1, worstP = 0;
            int last = -1;
            (double P, double Pdc, System.Numerics.Complex Z) ev = default;
            for (int k = 0; k < inner; k++)
            {
                int j = Array.FindIndex(pts, pt => pt.DriverDrive >= vn[k]);
                if (j <= 0) continue;
                var (a, b) = (pts[j - 1], pts[j]);
                double t = (vn[k] - a.DriverDrive) / Math.Max(1e-12, b.DriverDrive - a.DriverDrive);
                var z = a.DriverLoad + t * (b.DriverLoad - a.DriverLoad);
                // the output in amplitude: linear in power it misreads the square law at small drive
                double ra = Math.Sqrt(a.PoutW), po = Math.Pow(ra + t * (Math.Sqrt(b.PoutW) - ra), 2), pd = a.PdcW + t * (b.PdcW - a.PdcW);
                int i = fi * inner + k;
                var zh = new System.Numerics.Complex(zr[i], zi[i]);
                worstV = Math.Max(worstV, RfVswr(zh, z));
                worstP = Math.Max(worstP, Math.Abs(pw[i] / po - 1));
                last = k; ev = (po, pd, z);
            }
            if (last < 0) { rows.Add(new JsonArray(F(fs[fi] / 1e9, "0.###"), "—", "—", "—", "—", "—")); continue; }
            int h = fi * inner + last;
            rows.Add(new JsonArray(F(fs[fi] / 1e9, "0.###"), Pair(pw[h], ev.P, "0"), Pair(100 * pw[h] / pdc[h], 100 * ev.P / ev.Pdc, "0.0"),
                $"{Zs(new(zr[h], zi[h]))} / {Zs(ev.Z)}", F(worstV, "0.0000"), F(100 * worstP, "0.00")));
        }
        messages.Add(Designer.Msg("info", "Lineup: evaluator with 0 dB interstage loss (placed lossless)."));
    }

    /// <summary>The VSWR between two impedances: s = (z₂ − z₁)/(z₂ + z₁*).</summary>
    private static double RfVswr(System.Numerics.Complex z1, System.Numerics.Complex z2)
    {
        double m = ((z2 - z1) / (z2 + System.Numerics.Complex.Conjugate(z1))).Magnitude;
        return (1 + m) / (1 - m);
    }

    /// <summary>The problem the evaluator solves for the placed design: through the splitter (its loading included) when
    /// one is placed.</summary>
    private static PaProblem Solved(PlaceSpec spec) => spec.Splitter is { } sd ? Splitter.Apply(spec.Problem, sd) : spec.Problem;

    /// <summary>Drive-up (R-doh12-4): HB over the band and drive read as a grid, beside the evaluator's answer for the same
    /// design on the same grid (D-1); each cell of the table is "HB / evaluator".</summary>
    private static JsonObject DriveUp(Inputs inp, PlaceSpec spec, Phase4In q, Npy npy, JsonArray rows)
    {
        var p = Solved(spec);
        double[] fs = [.. spec.Frequencies], xs = [.. spec.Drives];
        var hb = Grid.FromRuns(p, fs, xs, npy.Reals("Pout_W").Values, npy.Reals("Pdc_W").Values, Phasors(npy));
        var ev = Evaluator.Solve(p, fs, xs);
        double back = p.SpecifiedPeak / TwoWay.Lambda(inp.OboDb);
        for (int fi = 0; fi < fs.Length; fi++)
        {
            double worst = 0;
            // the packaged bench sweeps past full drive
            int top = Array.FindLastIndex(xs, x => x <= 1 + 1e-9);
            for (int xi = 0; xi <= top; xi++)
                worst = Math.Max(worst, Math.Abs(hb.Pout[hb.Index(fi, xi)] / ev.Pout[ev.Index(fi, xi)] - 1));
            rows.Add(new JsonArray(F(fs[fi] / 1e9, "0.###"), Pair(hb.Pout[hb.Index(fi, top)], ev.Pout[ev.Index(fi, top)], "0"),
                Pair(100 * hb.Efficiency(fi, top), 100 * ev.Efficiency(fi, top), "0.0"),
                Pair(100 * hb.EfficiencyAtPower(fi, back).Efficiency, 100 * ev.EfficiencyAtPower(fi, back).Efficiency, "0.0"), F(100 * worst, "0.00")));
        }
        return new JsonObject
        {
            ["f"] = Arr(fs), ["x"] = Arr(xs), ["hbP"] = Arr(hb.Pout), ["hbE"] = Arr([.. hb.Pout.Select((v, i) => hb.Pdc[i] > 0 ? v / hb.Pdc[i] : 0)]),
            ["evP"] = Arr(ev.Pout), ["evE"] = Arr([.. ev.Pout.Select((v, i) => ev.Pdc[i] > 0 ? v / ev.Pdc[i] : 0)]),
        };
    }

    /// <summary>The bias, split and phase map of §8.1 (R-doh12-4): HB at the centre over the peaking phase offset, split,
    /// gate bias and drive, two sources at the gates; at each point the average efficiency for the signal, AM-AM and AM-PM,
    /// HB beside the evaluator's answer for the same changes. The design's point is the first row.</summary>
    private static JsonObject Map(Inputs inp, PlaceSpec spec, Npy npy, JsonArray rows)
    {
        var p = spec.Problem;
        double[] xs = [.. spec.Drives], fc = [p.Centre];
        var (pw, _) = npy.Reals("Pout_W");
        var (pd, _) = npy.Reals("Pdc_W");
        var vo = Phasors(npy);
        double[] ph = Placement.MapPhases, sp = Placement.MapSplits, vb = Placement.MapBiases;
        int nx = xs.Length, nPts = ph.Length * sp.Length * vb.Length;
        double avgPower = p.SpecifiedPeak / TwoWay.Lambda(inp.Distribution.PaprDb);
        var hbAvg = new double[nPts]; var evAvg = new double[nPts];
        var am = new (double Hb, double Ev)[nPts]; var pm = new (double Hb, double Ev)[nPts];
        for (int m = 0; m < nPts && (m + 1) * nx <= pw.Length; m++)
        {
            int a = m / (sp.Length * vb.Length), b = m / vb.Length % sp.Length, c = m % vb.Length;
            var pm_ = Point(p, ph[a], sp[b], vb[c]);
            var hb = Grid.FromRuns(pm_, fc, xs, pw[(m * nx)..((m + 1) * nx)], pd[(m * nx)..((m + 1) * nx)], vo[(m * nx)..((m + 1) * nx)]);
            var ev = Evaluator.Solve(pm_, fc, xs);
            hbAvg[m] = 100 * hb.AverageEfficiency(0, avgPower, inp.Distribution).Efficiency;
            evAvg[m] = 100 * ev.AverageEfficiency(0, avgPower, inp.Distribution).Efficiency;
            var (h1, h2) = InputDesign.Spread(hb, 0);
            var (e1, e2) = InputDesign.Spread(ev, 0);
            am[m] = (h1, e1); pm[m] = (h2, e2);
        }
        int Idx(int a, int b, int c) => (a * sp.Length + b) * vb.Length + c;
        void Row(string label, int i, string bias) => rows.Add(new JsonArray(label, bias, Pair(hbAvg[i], evAvg[i], "0.0"),
            Pair(am[i].Hb, am[i].Ev, "0.00"), Pair(pm[i].Hb, pm[i].Ev, "0.0")));
        int design = Idx(ph.Length / 2, sp.Length / 2, vb.Length / 2);
        Row("design", design, "0");
        for (int b = 0; b < sp.Length; b++)
            for (int a = 0; a < ph.Length; a++)
            {
                int best = Enumerable.Range(0, vb.Length).MaxBy(c => hbAvg[Idx(a, b, c)]);
                Row($"{F(sp[b], "0.0")}, {F(ph[a], "+0;-0;0")}", Idx(a, b, best), F(vb[best], "+0.0;-0.0;0"));
            }
        // the plot: average efficiency against the bias at the design's split, one curve per phase
        var hbS = new double[ph.Length * vb.Length]; var evS = new double[ph.Length * vb.Length];
        for (int a = 0; a < ph.Length; a++)
            for (int c = 0; c < vb.Length; c++) { hbS[a * vb.Length + c] = hbAvg[Idx(a, sp.Length / 2, c)]; evS[a * vb.Length + c] = evAvg[Idx(a, sp.Length / 2, c)]; }
        return new JsonObject { ["ph"] = Arr(ph), ["vb"] = Arr(vb), ["hb"] = Arr(hbS), ["ev"] = Arr(evS) };
    }

    /// <summary>One point of the map: the peaking device's EMF times <paramref name="split"/>, its drive lag plus
    /// <paramref name="dph"/> degrees and its gate bias plus <paramref name="dvg"/> volts — what the bench's split, dph and
    /// Vg_peak do.</summary>
    private static PaProblem Point(PaProblem p, double dph, double split, double dvg)
    {
        var devs = p.Devices.ToArray();
        var drives = p.Drives.ToArray();
        var d = (Level1Device)devs[1];
        devs[1] = d with { GateBias = d.GateBias + dvg, Input = d.Input with { Emf = d.Input.Emf * split } };
        drives[1] = drives[1] with { PhaseDeg = drives[1].PhaseDeg + dph };
        return p with { Devices = devs, Drives = drives };
    }

    private static System.Numerics.Complex[] Phasors(Npy npy)
    {
        if (!npy.Has("Vo_re")) return new System.Numerics.Complex[npy.Reals("Pout_W").Values.Length];
        var (re, _) = npy.Reals("Vo_re");
        var (im, _) = npy.Reals("Vo_im");
        return [.. re.Select((r, i) => new System.Numerics.Complex(r, im[i]))];
    }

    private static JsonArray Arr(IEnumerable<double> v) => new([.. v.Select(x => (JsonNode)x)]);

    /// <summary>The run's curves, HB laid over the evaluator (D-1): η against output power at each band-map frequency, and
    /// average efficiency against the peaking bias at each phase offset (§8.1's map, at the design's split).</summary>
    public static void Views(JsonNode? state, JsonObject views, List<double> payload)
    {
        static double[] D(JsonNode? a) => a is JsonArray arr ? [.. arr.Select(v => (double)v!)] : [];
        var run = state?["run12"] as JsonObject;
        if (run?["driveup"] is JsonObject du)
        {
            double[] fs = D(du["f"]), xs = D(du["x"]);
            int nx = xs.Length;
            var curves = new[] { (D(du["hbP"]), D(du["hbE"])), (D(du["evP"]), D(du["evE"])) };
            double top = curves.SelectMany(c => c.Item1).DefaultIfEmpty(1).Max(), bottom = curves.SelectMany(c => c.Item1).Where(v => v > 0).DefaultIfEmpty(1).Min();
            double lo = Math.Floor(10 * Math.Log10(bottom * 1000)), hi = Math.Ceiling(10 * Math.Log10(top * 1000));
            var pout = Enumerable.Range(0, (int)((hi - lo) / 0.25) + 1).Select(i => lo + 0.25 * i).ToArray();
            var d = new PlotData(payload).Axis("fhb", "Hz", fs).Axis("phb", "dBm", pout);
            string[] names = ["EffHB", "EffEv"];
            for (int c = 0; c < 2; c++)
            {
                var (P, E) = curves[c];
                var cube = new double[fs.Length * pout.Length];
                for (int fi = 0; fi < fs.Length && (fi + 1) * nx <= P.Length; fi++)
                {
                    // along the drive, the output power made monotone (its running maximum), as the evaluator's plots read it
                    var pw = new List<double>(); var ef = new List<double>();
                    for (int xi = 0; xi < nx; xi++)
                    {
                        double v = P[fi * nx + xi];
                        if (v <= 0 || (pw.Count > 0 && v <= pw[^1])) continue;
                        pw.Add(v); ef.Add(E[fi * nx + xi]);
                    }
                    for (int j = 0; j < pout.Length; j++)
                    {
                        double w = Math.Pow(10, pout[j] / 10) / 1000;
                        cube[fi * pout.Length + j] = pw.Count > 1 && w >= pw[0] && w <= pw[^1] ? 100 * Lerp(w, pw, ef) : double.NaN;
                    }
                }
                d.Real(names[c], ["fhb", "phb"], cube);
            }
            views["hbDrive"] = d.View(new JsonObject
            {
                ["title"] = "Drive-up: HB and evaluator", ["x"] = new JsonObject { ["label"] = "Pout (dBm)" },
                ["y"] = new JsonObject { ["label"] = "η (%)", ["min"] = 0, ["max"] = 90 },
                ["traces"] = new JsonArray(new JsonObject { ["cube"] = "EffHB", ["label"] = "HB" }, new JsonObject { ["cube"] = "EffEv", ["label"] = "evaluator" }),
            });
        }
        if (run?["idq"]?["curves"] is JsonArray bias)
        {
            foreach (var (view, x, y, title, label) in new[] { ("hbBias", "pout", "gain", "Gain at each quiescent current", "Gain (dB)"), ("hbIm3", "tones", "im3", "Two tones at each quiescent current", "IM3 (dBc)") })
            {
                var d = new PlotData(payload);
                var traces = new JsonArray();
                foreach (var (c, k) in bias.OfType<JsonObject>().Select((c, k) => (c, k)))
                {
                    double[] at = D(c[x]);
                    if (at.Length == 0) continue;
                    d.Axis($"p{k}", "dBm", at).Real($"C{k}", [$"p{k}"], D(c[y]));
                    traces.Add(new JsonObject { ["cube"] = $"C{k}", ["label"] = $"{F((double)c["idq"]!, "0")} mA" });
                }
                if (traces.Count > 0) views[view] = d.View(new JsonObject { ["title"] = title, ["x"] = new JsonObject { ["label"] = view == "hbIm3" ? "Average Pout (dBm)" : "Pout (dBm)" }, ["y"] = new JsonObject { ["label"] = label }, ["traces"] = traces });
            }
        }
        if (run?["map"] is JsonObject mp)
        {
            double[] ph = D(mp["ph"]), vb = D(mp["vb"]);
            var d = new PlotData(payload).Axis("dph", "°", ph).Axis("dvg", "V", vb).Real("AvgHB", ["dph", "dvg"], D(mp["hb"])).Real("AvgEv", ["dph", "dvg"], D(mp["ev"]));
            views["hbMap"] = d.View(new JsonObject
            {
                ["title"] = "Map at the design's split: one curve per Δφ", ["x"] = new JsonObject { ["label"] = "Peaking ΔVg (V)" },
                ["y"] = new JsonObject { ["label"] = "Average η (%)" },
                ["traces"] = new JsonArray(new JsonObject { ["cube"] = "AvgHB", ["label"] = "HB" }, new JsonObject { ["cube"] = "AvgEv", ["label"] = "evaluator" }),
            });
        }
    }

    private static double Lerp(double x, List<double> xs, List<double> ys)
    {
        int j = 1;
        while (j < xs.Count - 1 && xs[j] < x) j++;
        double t = (x - xs[j - 1]) / (xs[j] - xs[j - 1]);
        return ys[j - 1] + t * (ys[j] - ys[j - 1]);
    }

    public static void Readouts(Inputs inp, Phase4 p4, Phase4In q, JsonNode? state, JsonObject ro, JsonObject steps)
    {
        RunTable(state, ro);
        if (state?["p12"] is not JsonObject p12)
        {
            ro["placeInfo"] = "Not placed. Place writes the cells.";
            ro["conflicts"] = Designer.Table(["Cell", "Value", "Tool wrote", "Schematic", "Tool now"], ["", "", "", "", ""], []);
            steps["circuit"] = "notStarted";
            return;
        }
        var changes = Changes(inp, p4, q, p12);
        var conflicts = (p12["conflicts"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        int pinned = (p12["pinned"] as JsonObject)?.Sum(c => c.Value!.AsObject().Count) ?? 0;
        ro["placeInfo"] = $"Placed as {(string?)p12["name"]}. " + (changes.Count == 0 ? "Up to date." : $"Out of date: {changes.Count} values.")
            + (pinned > 0 ? $" {pinned} pinned." : "") + $"\nLevel 1; {Drives(inp, q)}.";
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
