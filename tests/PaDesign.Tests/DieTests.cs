using System.Text.Json.Nodes;
using CircuitRF.Cli;
using CircuitRF.Core.Netlist;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;
using CircuitRF.PaDesign;
using CircuitRF.PaDesign.Plugin;

namespace CircuitRF.PaDesign.Tests;

/// <summary>A single path on one die: what its page says of the area, and what its button designs.</summary>
[Collection("designer host")]
public sealed class DieTests : IDisposable
{
    private const string Tech = "mmic-GaN_2LM_100um";
    private readonly string _root = Directory.CreateTempSubdirectory("crf-die-").FullName;
    private readonly string _ws, _staging;

    public DieTests()
    {
        WorkspaceCreate.Create(_root, "ws", Tech);
        (_ws, _staging) = (Path.Combine(_root, "ws"), Directory.CreateDirectory(Path.Combine(_root, "staging")).FullName);
        var host = new PluginHostServices(_staging, _ws, PluginVerbs.Instance);
        (Designer.Staging, Designer.Workspace) = (_staging, _ws);
        Designer.Host = (_, call) => host.Answer(call, null, CancellationToken.None, fromButton: true);
    }

    public void Dispose()
    {
        (Designer.Host, Designer.Staging, Designer.Workspace) = (null, null, null);
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private static JsonObject Params() => new()
    {
        ["amplifier"] = "Single path", ["form"] = FormFactor.Mmic, ["bands"] = new JsonArray(new JsonObject { ["band"] = "n78", ["low"] = 3.3e9, ["high"] = 3.8e9 }),
        ["dieW"] = 3e-3, ["dieH"] = 2.5e-3,
    };

    private static DieSpec Spec(Inputs inp)
    {
        var h = Designer.Compute(inp, null);
        var p4 = Networks.Compute(inp, h, null);
        return DieStep.Spec(inp, p4, CircuitStep.Spec(inp, p4, InputStep.Compute(inp, p4, null))).Spec;
    }

    /// <summary>The area is worked out on the artwork a placed part gets: every part of every block is as large in the layout made from the block's schematic as the page took it to be.</summary>
    [Fact]
    public void TheAreaIsThatOfThePartsAsTheyAreDrawn()
    {
        var p = Params();
        Designer.Answer(new JsonObject { ["type"] = "update", ["id"] = 1, ["params"] = p });     // the form factor picks the process
        var inp = Inputs.Read(p);
        Assert.Equal(Tech, inp.DieTech);
        var spec = Spec(inp);
        var taken = DieStep.Drawn(inp, spec, null).Parts.Where(b => b.Block != DieStep.Via).ToDictionary(b => (b.Block, b.Name));
        int seen = 0;
        foreach (var (block, a, z, tail) in PaDie.Blocks)
        {
            CellCreate.Create(_ws, tail);
            string csch = Path.Combine(_ws, tail, "schematic", tail + ".csch");
            // the block's own parts at the top level, between two ports
            string body = string.Join("\n", PaDie.Block(spec, block, tail).Cnl.Split('\n').Where(l => l.StartsWith("  ", StringComparison.Ordinal)).Select(l => l.Trim()));
            var (lib, tb) = new CnlReader().Read($"Port:P1 {a} 0 Num=1\n{body}\nPort:P2 {z} 0 Num=2\n", tail, _ws);
            SchematicPersistence.SaveToFile(csch, NetlistSchematic.Build(lib, tb, _ws).Schematic!, tail);
            var laid = LayoutFromSchematic.Run(csch);
            Assert.Null(laid.Refusal);
            foreach (var part in LayoutPersistence.LoadFromFile(laid.LayoutPath).Instances.Where(i => taken.ContainsKey((block, i.SchematicId ?? ""))))
            {
                var box = CellLayoutResolver.Resolve(part.CellRef, Path.GetDirectoryName(laid.LayoutPath)!).View!.Shapes.Select(LayoutGeometry.BboxOf).Aggregate((x, y) => x.Union(y));
                var want = taken[(block, part.SchematicId!)];
                Assert.Equal((want.W, want.H), ((box.MaxX - box.MinX) * 1e-9, (box.MaxY - box.MinY) * 1e-9), (x, y) => Math.Abs(x.Item1 - y.Item1) < 2e-9 && Math.Abs(x.Item2 - y.Item2) < 2e-9);
                seen++;
            }
        }
        Assert.Equal(taken.Count - 1, seen);        // all but the transistor
    }

    /// <summary>Design die: harmonic balance of the die that is placed gives the evaluator's power and average efficiency on the same output network, whose load is the one asked for.</summary>
    [Fact]
    public void ADesignedDie_GivesTheEvaluatorsNumbers_AndFits()
    {
        var p = Params();
        p["dieArr"] = FloorSpec.Folded;         // its long drain feed beside the transistor and not above it
        var (reply, _) = Designer.Answer(new JsonObject { ["type"] = "action", ["name"] = "die", ["id"] = 1, ["params"] = p });
        var rows = reply["state"]!["die"]!["rows"]!.AsArray().Select(r => r!.AsArray().Select(c => ((string)c!).Split(" / ").Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray()).ToArray()).ToList();
        Assert.Equal(3, rows.Count);
        foreach (var r in rows)
        {
            Assert.InRange(10 * Math.Log10(r[1][0] / r[1][1]), -0.4, 0.4);      // peak power, dB
            Assert.InRange(r[3][0] - r[3][1], -1, 1);                           // average efficiency, points
            Assert.InRange(r[6][0], 1, 1.15);                                   // the load, VSWR
        }
        Assert.True(!((string)reply["readouts"]!["dieFit"]!).Contains("does not fit"), (string)reply["readouts"]!["dieFit"]!);
        Assert.NotEmpty(reply["set"]!["dieParts"]!.AsArray());
    }

    // the die as Design die leaves it, on a model a layout can be drawn of
    private JsonObject Designed(params (string Name, JsonNode Value)[] more)
    {
        const string Model = "radar_gan_8x250.cmodel";
        string repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "VERSION"))) repo = Path.GetDirectoryName(repo)!;
        File.Copy(Path.Combine(repo, "examples", "Class AB Packaged", Model), Path.Combine(_ws, Model), true);
        var p = Params();
        p["model"] = Path.Combine(_ws, Model);
        Designer.Answer(new JsonObject { ["type"] = "update", ["id"] = 1, ["params"] = p });     // the form factor picks the process
        p["dieParts"] = new JsonArray([.. new[] { ("No", 2.5), ("Do", 50), ("Co", 0.61), ("Cbo", 9), ("Nf", 4.5), ("Df", 105), ("Cby", 15), ("Ni", 2.5), ("Di", 73), ("Ci", 2.1), ("Cbi", 9), ("Rg", 0.5), ("Rb", 50), ("Cgb", 9) }
            .Select(v => (JsonNode)new JsonObject { ["part"] = v.Item1, ["value"] = v.Item2 })]);
        foreach (var (name, value) in more) p[name] = value.DeepClone();
        return p;
    }

    /// <summary>Place, for the die and its blocks; the state after it.</summary>
    private JsonNode Place(JsonObject p, JsonNode? state)
    {
        var said = Designer.Commit(new JsonObject { ["type"] = "commit", ["id"] = 2, ["params"] = p.DeepClone(), ["state"] = state?.DeepClone() });
        var manifest = PluginManifestReader.Read(FormFactorTests.Manifest().ToJsonString()).Manifest!;
        foreach (var c in said["cells"]!.AsArray().Where(c => c!["derive"]?["keep"] is not null || ((string)c["name"]!).Contains("_die_", StringComparison.Ordinal) && !((string)c["name"]!).EndsWith("_driveup", StringComparison.Ordinal)))
        {
            var r = PluginPlacement.Place(new PluginPlacementRequest(_ws, manifest, new PluginPlacedCell((string)c!["name"]!, [.. c["files"]!.AsArray().Select(f => Path.Combine(_staging, (string)f!))])
                { Derive = PlacedDerive.Parse(c["derive"], out _), Technology = (string?)c["technology"] }, [], Replace: true) { Folder = "Amplifier" });
            Assert.Equal(PluginPlacementOutcome.Placed, r.Outcome);
        }
        return said["state"]!;
    }
    private string Clay(string cell) => Path.Combine(_ws, "Amplifier", cell, "layout", cell + ".clay");
    private int LvsErrors(string cell = "Amplifier_die") => (int)Designer.Host!(null, new JsonObject { ["call"] = "lvs", ["path"] = Path.Combine(_ws, "Amplifier", cell) })["errors"]!;

    /// <summary>A die in a package and one wired to a board are each joined as their schematics have them, board and wires with them, and what is solved of a mount has a port on every pad
    /// of the die and every line of the board.</summary>
    [Theory]
    [InlineData(MountStep.Packaged, "qfn")]
    [InlineData(MountStep.Board, "brd")]
    public void AMountedDie_IsJoinedAsItsSchematic_AndHasAPortOnEveryPad(string mount, string tail)
    {
        var manifest = PluginManifestReader.Read(FormFactorTests.Manifest().ToJsonString()).Manifest!;
        var (pcb, no) = PluginParams.ResolveValue(manifest.Params.First(q => q.Name == "pcbTech"), "pcb-2layer_RO4350B_20mil_1oz", new PluginParamContext(_ws));
        Assert.Null(no);
        Place(Designed(("mount", mount), ("mountType", "QFN-6x6-20"), ("pcbTech", pcb!), ("placeName", "Amplifier")), null);
        Assert.All(new[] { "", "_eval" }, c => Assert.Contains(LayoutPersistence.LoadFromFile(Clay($"Amplifier_die_{tail}{c}")).Instances, i => i.SchematicId == "X1"));
        Assert.Equal(0, LvsErrors($"Amplifier_die_{tail}"));
        Assert.Equal(0, LvsErrors($"Amplifier_die_{tail}_eval"));
        string view = Path.Combine(_ws, "Amplifier", $"Amplifier_die_{tail}_em", "3d", $"Amplifier_die_{tail}_em.c3d");
        var ports = JsonNode.Parse(File.ReadAllText(view))!["Ports"]!.AsArray();
        Assert.Equal(["P1", "P2", "P3", "P4", "X1.OUT", "X1.RF", "X1.VDD", "X1.VG"], ports.Select(q => (string)q!["Name"]!).Order(StringComparer.Ordinal));
    }

    /// <summary>A die face down has a bump on every pad and two metals of its own under every port, its lines and ground copper keep the board's rules, and it is joined as its schematic has it.</summary>
    [Fact]
    public void ADieFaceDown_StandsOnABumpUnderEveryPad()
    {
        var manifest = PluginManifestReader.Read(FormFactorTests.Manifest().ToJsonString()).Manifest!;
        var (pcb, _) = PluginParams.ResolveValue(manifest.Params.First(q => q.Name == "pcbTech"), "pcb-2layer_RO4350B_20mil_1oz", new PluginParamContext(_ws));
        Place(Designed(("mount", MountStep.Flip), ("padPitch", 450e-6), ("pcbTech", pcb!), ("placeName", "Amplifier")), null);
        foreach (string cell in new[] { "", "_em" })
        {
            var layout = LayoutPersistence.LoadFromFile(Clay($"Amplifier_die_flip{cell}"));
            var die = layout.Instances.Single(i => i.SchematicId == "X1");
            Assert.Equal((true, true), (die.FaceDown, die.MirrorX));
            Assert.Equal(3 * 8, layout.Shapes.OfType<CircleShape>().Count(s => s.Generated == "placed:bumps.X1"));      // a bump, its land and its mask opening
            Assert.Equal(0, LvsErrors($"Amplifier_die_flip{cell}"));
        }
        Assert.Equal(0, LvsErrors("Amplifier_die_flip_eval"));
        string view = Path.Combine(_ws, "Amplifier", "Amplifier_die_flip_em", "3d", "Amplifier_die_flip_em.c3d");
        var ports = JsonNode.Parse(File.ReadAllText(view))!["Ports"]!.AsArray();
        Assert.Equal(["P1", "P2", "P3", "P4", "X1.OUT", "X1.RF", "X1.VDD", "X1.VG"], ports.Select(q => (string)q!["Name"]!).Order(StringComparer.Ordinal));
        // from the pad through the die to the metal on its back
        Assert.All(ports.Where(q => ((string)q!["Name"]!).StartsWith("X1", StringComparison.Ordinal)), q => Assert.Equal(100_000, (long)q!["Rect"]!["Size"]![1]!));
    }

    /// <summary>A placed die is its blocks, its transistor and its pads, joined as its schematic has them. A block moved and a line redrawn by hand are there after a value changed and the
    /// design is placed again, and with the block's place read back the die is whole again round it.</summary>
    [Fact]
    public void APlacedDie_IsJoinedAsItsSchematic_AndKeepsWhatWasChangedInIt()
    {
        var p = Designed();
        var state = Place(p, null);
        var die = LayoutPersistence.LoadFromFile(Clay("Amplifier_die"));
        Assert.Equal(["Q1", "X_dfeed", "X_gfeed", "X_in", "X_out"], die.Instances.Select(i => i.SchematicId!).Where(n => n[0] is 'Q' or 'X').Order(StringComparer.Ordinal));
        Assert.Equal(8, die.Instances.Count(i => i.SchematicId!.StartsWith('P')));       // four pads, and two for the probe beside each RF one
        Assert.Equal(["OUT", "RF", "VDD", "VG"], die.Pins.Select(q => q.Name).Order());
        Assert.Equal(0, LvsErrors());

        var moved = die.Instances.Single(i => i.SchematicId == "X_out");
        (moved.X, moved.Y) = (moved.X + 150_000, moved.Y - 60_000);
        LayoutPersistence.SaveToFile(Clay("Amplifier_die"), die);
        var match = LayoutPersistence.LoadFromFile(Clay("Amplifier_die_out"));
        var line = match.Shapes.OfType<RectShape>().MaxBy(r => r.Y2 - r.Y1)!;
        long edge = line.X1 -= 3000;
        LayoutPersistence.SaveToFile(Clay("Amplifier_die_out"), match);

        p["dieParts"]!.AsArray().First(r => (string)r!["part"]! == "Co")!["value"] = 0.9;
        state = Place(p, state);
        var again = LayoutPersistence.LoadFromFile(Clay("Amplifier_die")).Instances.Single(i => i.SchematicId == "X_out");
        Assert.Equal((moved.X, moved.Y), (again.X, again.Y));
        Assert.Contains(LayoutPersistence.LoadFromFile(Clay("Amplifier_die_out")).Shapes.OfType<RectShape>(), r => r.X1 == edge);

        var (read, _) = Designer.Answer(new JsonObject { ["type"] = "action", ["name"] = "readFloor", ["id"] = 3, ["params"] = p.DeepClone(), ["state"] = state.DeepClone() });
        Assert.Equal(("150 um", "-60 um"), ((string)read["set"]!["floorOutX"]!, (string)read["set"]!["floorOutY"]!));
        (p["floorOutX"], p["floorOutY"]) = (150e-6, -60e-6);
        Place(p, read["state"]);
        Assert.Equal(0, LvsErrors());
        Assert.Contains(LayoutPersistence.LoadFromFile(Clay("Amplifier_die_out")).Shapes.OfType<RectShape>(), r => r.X1 == edge);
    }

    /// <summary>EM of a placed die has every capacitor, film resistor and the transistor cut out of each side, on ports the mesh can drive, and a line redrawn by hand puts
    /// that side's solve out of date and not the other's.</summary>
    [Fact]
    public void EachSideOfADie_IsSolvedWithoutItsParts_AndAgainOnlyWhereItChanged()
    {
        var p = Designed();
        var state = Place(p, null);
        var host = Designer.Host!;
        List<string> refused = [];
        var solved = new Dictionary<string, JsonNode>();
        Designer.Host = (id, call) =>
        {
            if ((string?)call["call"] != "simulate" || ((string?)call["cnl"])?.EndsWith(".cem", StringComparison.Ordinal) != true) return host(id, call);
            // the setup is judged, and answered without its solve
            string cem = Path.Combine(_ws, (string)call["cnl"]!), name = Path.GetFileNameWithoutExtension(cem);
            var dry = call.DeepClone().AsObject();
            dry["dryRun"] = true;
            if ((string?)host(id, dry)["error"] is { } no) refused.Add($"{name}: {no}");
            solved[name] = JsonNode.Parse(File.ReadAllText(cem))!;
            string file = Path.Combine(_ws, name + ".s1p");
            File.WriteAllText(file, "! mesh unknowns: 10\n! Port[1] = Q1.1\n# GHz S RI R 50\n1 0 0\n");
            return new JsonObject { ["touchstone"] = file };
        };
        JsonObject Say(string type, string? name = null) => Designer.Answer(new JsonObject { ["type"] = type, ["name"] = name, ["id"] = 3, ["params"] = p.DeepClone(), ["state"] = state.DeepClone() }).Item1;
        string[] Status(JsonObject said) => [.. said["readouts"]!["dieEmSolves"]!["rows"]!.AsArray().Take(2).Select(r => (string)r![1]!)];

        var ran = Say("action", "dieEm");
        Assert.Empty(refused);
        Assert.Equal(["Amplifier_die_em_in", "Amplifier_die_em_out"], solved.Keys.Order());
        foreach (var (name, setup) in solved)
        {
            string[] parts = [.. PaDie.Blocks.Where(b => (b.Block is PaDie.OutputMatch or PaDie.DrainFeed) == name.EndsWith("out", StringComparison.Ordinal))
                .SelectMany(b => LayoutPersistence.LoadFromFile(Clay("Amplifier_die_" + b.Tail)).Instances.Where(i => i.SchematicId is ['C' or 'R', ..]).Select(i => $"X_{b.Tail}/{i.SchematicId}"))];
            Assert.NotEmpty(parts);
            Assert.Equal(parts.Append("Q1").Order(StringComparer.Ordinal), setup["ComponentPorts"]!.AsArray().Select(c => (string)c!).Order(StringComparer.Ordinal));
        }
        // the page keeps every value of a die on solved metal, not only those a rematch moves
        var spec = Spec(Inputs.Read(p));
        Assert.Equal(DieStep.Used(spec), DieStep.Used(spec with { Solves = [new(DieEm.Input, "a", []), new(DieEm.Output, "b", [])] }));

        state = ran["state"]!;
        Assert.Equal(["solved", "solved"], Status(Say("update")));

        var match = LayoutPersistence.LoadFromFile(Clay("Amplifier_die_out"));
        match.Shapes.OfType<RectShape>().MaxBy(r => r.Y2 - r.Y1)!.X1 -= 3000;
        LayoutPersistence.SaveToFile(Clay("Amplifier_die_out"), match);
        Assert.Equal(["solved", "out of date: layout edited"], Status(Say("update")));
    }

    /// <summary>A pad no line can be drawn to is refused by its name, with the sides it could be on.</summary>
    [Fact]
    public void APadOutOfReach_IsRefusedByName()
    {
        static JsonNode Pad(string what, string side) => new JsonObject { ["function"] = what, ["side"] = side, ["along"] = "", ["size"] = 100, ["probe"] = "No" };
        var p = Designed(("padSet", FloorStep.Typed), ("diePads", new JsonArray(Pad("RF in", "right"), Pad("RF out", "right"), Pad("Drain supply", "top"), Pad("Gate supply", "bottom"))));
        var (reply, _) = Designer.Answer(new JsonObject { ["type"] = "update", ["id"] = 1, ["params"] = p.DeepClone() });
        string said = string.Join("\n", reply["messages"]!.AsArray().Where(m => (string)m!["severity"]! == "error").Select(m => (string)m!["text"]!));
        Assert.Contains("No way to the pad RF on the right. It can be on the left", said);
    }

    /// <summary>A die of lines has the metal between its blocks as lines of its schematic, and placed again with a line changed it is new round it: what the design itself drew
    /// does not count as moved by hand.</summary>
    [Fact]
    public void ADieOfLines_IsJoinedByLinesOfItsSchematic_AndFollowsAChangedLine()
    {
        var p = Designed(("dieOut", "Distributed"), ("dieIn", "Distributed"));
        p["dieParts"] = new JsonArray(new JsonObject { ["part"] = "Lo", ["value"] = 2000.0 });
        var state = Place(p, null);
        Assert.Contains(LayoutPersistence.LoadFromFile(Clay("Amplifier_die")).Instances, i => i.SchematicId == "WD1");
        Assert.Equal(0, LvsErrors());
        p["dieParts"] = new JsonArray(new JsonObject { ["part"] = "Lo", ["value"] = 1500.0 });
        var (reply, _) = Designer.Answer(new JsonObject { ["type"] = "update", ["id"] = 1, ["params"] = p.DeepClone(), ["state"] = state.DeepClone() });
        Assert.DoesNotContain(reply["messages"]!.AsArray(), m => ((string)m!["text"]!).StartsWith("Blocks were moved", StringComparison.Ordinal));
        Place(p, state);
        Assert.Equal(0, LvsErrors());
    }

    /// <summary>A Doherty placed on a die is joined as its schematic has it, in both arrangements, and its combiner shows the main transistor its load where the peaking one turns
    /// on and both theirs at the peak.</summary>
    [Fact]
    public void ADohertyOnADie_IsJoinedAsItsSchematic_AndShowsBothTransistorsTheirLoads()
    {
        var p = Designed(("amplifier", "Doherty"), ("power", 5.0), ("powerIs", "average"), ("obo", 8.0), ("stages", "final only"), ("dieOut", "Lumped"), ("dieIn", "Lumped"), ("placeName", "Amplifier"), ("mainDies", 1.0), ("peakDies", 1.0));
        p.Remove("dieParts");
        var spec = Spec(Inputs.Read(p));
        double[] fs = [3.3e9, 3.55e9, 3.8e9], inside = [.. spec.Place.Problem.Devices.Select(PaDie.Inside)];
        IEnumerable<System.Numerics.Complex> Misses(System.Numerics.Complex[,] s, int k)
        {
            var l = PaDie.Loads(PaDie.Seen(s, fs[k], inside), spec.Place.Problem);
            return [l.Break, l.Main, l.Peaking];
        }
        string[] output = PaDie.Side(spec, true), ports = PaDie.Ports(spec, true);
        var tuned = DieStep.Tune(Inputs.Read(p), null, spec, output, ports, fs, m => [.. m.SelectMany(Misses).SelectMany(z => (double[])[z.Real, z.Imaginary])], [])!;
        var shown = DieStep.Networks(Inputs.Read(p), null, spec, output, ports, [tuned], fs[0], fs[^1], 3, [])!;
        for (int k = 0; k < 3; k++) Assert.All(Misses(shown[0][k], k), miss => Assert.InRange(miss.Magnitude, 0, k == 1 ? 0.2 : 0.35));      // a VSWR of 1.5 at the centre, 2.1 at 15 % of bandwidth

        p["dieParts"] = new JsonArray([.. DieStep.Used(spec).Select(n => (JsonNode)new JsonObject { ["part"] = n, ["value"] = tuned[n] / DieStep.One(n) })]);
        Place(p, null);
        Assert.Equal(["OUT", "RF", "VDD", "VG", "VGP"], LayoutPersistence.LoadFromFile(Clay("Amplifier_die")).Pins.Select(q => q.Name).Order());
        Assert.Equal(0, LvsErrors());
    }
}
