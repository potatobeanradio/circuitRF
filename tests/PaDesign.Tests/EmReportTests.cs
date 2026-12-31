using System.Text.Json.Nodes;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Plugins;
using CircuitRF.PaDesign.Plugin;
using CircuitRF.WBond;

namespace CircuitRF.PaDesign.Tests;

/// <summary>What a report says of the 3D EM solves under it, and which runs it may use.</summary>
[Collection("designer host")]
public sealed class EmReportTests
{
    /// <summary>A solve's row comes from the result's own header and matrices, and what nothing states is empty.</summary>
    [Fact]
    public void ASolvesRow_IsWhatItsFileSays()
    {
        string dir = Directory.CreateTempSubdirectory("crf-solve").FullName;
        try
        {
            // the second matrix has singular values 1.1 and 0.1
            string file = Path.Combine(dir, "A_pkg Driven.emerge.s2p");
            File.WriteAllText(file, """
                ! circuitRF-EM written: 2026-12-30 12:23:11Z
                ! circuitRF-EM model: EMerge 3.0.10
                ! circuitRF-EM 3D mesh: 43770 tetrahedra, element order 2, sized at 3 GHz; S extrapolated to an element size of zero from this mesh and one 1.6 times as coarse at metal
                ! circuitRF-EM 3D run: preset Draft; 43770 tetrahedra; 315526 unknowns; adaptive sweep, 17 frequency sample(s), estimated error 0.00055
                ! circuitRF-EM 3D run cost: wall 127 s; EMerge peak memory 7.4 GB
                # GHz S RI R 50
                0 0 0 1 0 1 0 0 0
                10.8 0.5 0 0.6 0 0.6 0 0.5 0
                """);
            var s = EmSolves.Read("Package", file);
            Assert.Equal(["Package", "EMerge 3.0.10", "43,770", "315,526", "2", "3 GHz", "", "2", "", "0–10.8 GHz", "17 freq.", "127 s", "7.4 GB", "1.1000"], s.Row()[..14]);
            Assert.StartsWith("2026-12-", s.Row()[14]);
            Assert.StartsWith("Refined", ReportStep.MeshSaid("package", false, [s]));
            Assert.StartsWith("Not refined", ReportStep.MeshSaid("package", false, [s with { Coarser = null }]));
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>A DPD run made on 3D is of its solves: it neither stands in for one on equations nor outlives a new solve.</summary>
    [Fact]
    public void ADpdRun_BelongsToWhatItRanOn()
    {
        var state = new JsonObject { ["run15"] = new JsonObject { ["design"] = "A", ["f"] = 1 }, ["run15em"] = new JsonObject { ["design"] = "A", ["solves"] = "one", ["f"] = 2 } };
        EmStep.Solves On(string key) => new(c => c, null, key, []);
        Assert.Equal(1, (int)CircuitStep.DpdOf(state, "A", null)!["f"]!);
        Assert.Equal(2, (int)CircuitStep.DpdOf(state, "A", On("one"))!["f"]!);
        Assert.Null(CircuitStep.DpdOf(state, "A", On("two")));
        Assert.Null(CircuitStep.DpdOf(state, "B", null));
        // the solve with the wires as drawn takes over; a run on the quick one before it still counts, and says so
        Assert.NotNull(CircuitStep.DpdOf(state, "A", On("two") with { Quick = ("one", []) }));
    }

    /// <summary>A result on 3D EM is never said without its wires, and only one with the wires as drawn stands without a reservation.</summary>
    [Fact]
    public void AResultOn3D_SaysItsWires()
    {
        EmStep.Solves On(string wires) => new(c => c, null, "", [], wires);
        Assert.Equal(("3D EM-based Model, wires As drawn", ""), (On("As drawn").Named, On("As drawn").Unconfirmed));
        Assert.Equal(("3D EM-based Model, wires Ribbon per array", "not confirmed with wires as drawn"), (On("Ribbon per array").Named, On("Ribbon per array").Unconfirmed));
        Assert.Equal("how the bond wires were solved is not recorded", On("").Unconfirmed);
        Assert.Equal("3D EM-based Model, wires Ribbon per array", EmStep.RanOn(JsonNode.Parse("""{"on":"3D EM","wires":"Ribbon per array"}""")));
        Assert.Equal("Equation-based Model", EmStep.RanOn(new JsonObject()));
    }

    /// <summary>A retune is told apart from a design as equations gave it, and a design made anew on equations forgets it.</summary>
    [Fact]
    public void WhatADesignHasBeenThroughOn3D_IsKept_AndEndsWithANewBoard()
    {
        var state = new JsonObject { ["emlog"] = new JsonObject { ["rounds"] = new JsonArray(new JsonObject { ["what"] = "solve" }) } };
        Assert.False(EmStep.Retuned(state));
        EmStep.Note("rematch", null!, null!, null, state, state);
        Assert.True(EmStep.Retuned(state));
        EmStep.Note("board", null!, null!, null, state, state);
        Assert.False(EmStep.Retuned(state));
        Assert.Equal([("C1", "10.0 pF"), ("TI", "2.00 × 5.00 mm"), ("RW", "100 Ω")], EmStep.Lines("  C:C1 a b C=1e-11 Footprint=smt:0603\n  MLIN:TI a in W=2 mm L=5 mm\n  R:RW a b R=100"));
    }

    /// <summary>A result is of the placed schematic as it is: with an edit in a cell below it, saved or not, and with the page's own signal; another design, or a bench on another solve, is refused.</summary>
    [Fact]
    public void AResultIsRunFromThePlacedSchematic()
    {
        string ws = Directory.CreateTempSubdirectory("crf-placed-").FullName;
        var (host, staging, workspace) = (Designer.Host, Designer.Staging, Designer.Workspace);
        try
        {
            string Csch(string cell) => Path.Combine(ws, "D", cell, "schematic", cell + ".csch");
            void Write(string cell, string cnl)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Csch(cell))!);
                File.WriteAllText(Path.ChangeExtension(Csch(cell), ".cnl"), cnl);
                File.WriteAllText(Csch(cell), "");
            }
            const string Tail = "end part\nMOD_Source:SRC rf 0 Carrier[1]=\"NR;BW=20MHz\"\nanalysis DPD1 type=dpd Iterations=3\n", Bench = "define part (A B)\n  R:R1 A B R=50\n" + Tail;
            Write("part", "R:R1 A B R=50\n");
            Write("x_dpd", Bench);
            // as circuitRF writes an extraction: two spaces, spaces round a value's =, names from the workspace
            string drawn = "technology \"tech/a.ctech\"\ndefine part (A B)\n  Rg = 2\n  R:R1  A  B  R=51\n  SnP:S1  A  B  File=\"results/a b.s2p\"\n" + Tail;
            string[] open = [];
            (Designer.Staging, Designer.Workspace) = (ws, ws);
            Designer.Host = (_, call) =>
            {
                if ((string?)call["call"] == "unsaved") return new() { ["known"] = true, ["files"] = Designer.Strings(open) };
                Assert.Equal("D/x_dpd", (string?)call["path"]);
                File.WriteAllText(Path.Combine(ws, "s.cnl"), drawn);
                return new() { ["cnl"] = "s.cnl", ["base"] = ws };
            };
            var state = new JsonObject { ["p12"] = new JsonObject { ["folder"] = "D" } };
            PlacedBench Read(string now, EmStep.Solves? on = null) => PlacedBench.Read(null, state, "x_dpd", now, on) is { Bench: { } b } ? b : throw new InvalidOperationException();

            var plain = Read(Bench);
            Assert.Null(plain.Changed);
            Assert.Contains("  Rg=2\n  R:R1 A B R=51\n", plain.Cnl);
            Assert.Contains($"File=\"{Path.GetFullPath("results/a b.s2p", ws).Replace('\\', '/')}\"", plain.Cnl);
            Assert.False(plain.Signal);

            var wide = Read(Bench.Replace("20MHz", "100MHz"));
            Assert.True(wide.Signal);
            Assert.Contains("BW=100MHz", wide.Cnl);

            open = [Csch("part")];
            Assert.Equal("part edited after Place, not saved", Read(Bench).Changed);
            var touched = PlacedBench.Touched(null, state)!.Value;
            Assert.Equal(["part"], touched.Cells);
            Assert.False(touched.Saved);
            open = [];
            File.SetLastWriteTimeUtc(Csch("part"), DateTime.UtcNow.AddMinutes(1));
            Assert.Equal("part edited after Place", Read(Bench).Changed);
            // a signal the user drew stays
            open = [Csch("x_dpd")];
            Assert.DoesNotContain("BW=100MHz", Read(Bench.Replace("20MHz", "100MHz")).Cnl);

            Assert.Contains("press Place", PlacedBench.Read(null, state, "x_dpd", Bench.Replace("R=50", "R=49")).Why);
            Assert.StartsWith("Press Place", PlacedBench.Read(null, state, "y_dpd", Bench).Why);
            EmStep.Solves On(string file) => new(c => c, null, "k", [(new EmBlock("whole", "x_em", "Whole"), Path.Combine(ws, "results", file))]);
            Read(Bench, On("a b.s2p"));
            Assert.EndsWith("of an earlier design.", PlacedBench.Read(null, state, "x_dpd", Bench.Replace("R=50", "R=49"), On("a b.s2p")).Why);
            Assert.StartsWith("Press Place", PlacedBench.Read(null, state, "x_dpd", Bench, On("final.s2p")).Why);
            // the 3D cells answer to the names they have on equations
            Assert.Equal("define X_module (A)\nend X_module\ndefine X_moduleamp (A)\n  X_module:X1 A\n", PlacedBench.AsDesigned("define X_module_em (A)\nend X_module_em\ndefine X_module_emamp (A)\n  X_module_em:X1 A\n"));
            Assert.Equal("define X_pkg (A)\ndefine X_board (A)\n  X_pkg:XP A\nX_boardamp:X1 a\ndefine X_boardamp (A)\n", PlacedBench.AsDesigned("define X_pkg_em (A)\ndefine X_em (A)\n  X_pkg_em:XP A\nX_emamp:X1 a\ndefine X_emamp (A)\n"));
        }
        finally
        {
            (Designer.Host, Designer.Staging, Designer.Workspace) = (host, staging, workspace);
            Directory.Delete(ws, true);
        }
    }

    /// <summary>Place keeps a wire's loop as its cell was written with it, so that the schematic, the layout and the 3D view hold the same wires; it used to draw each anew as an arch.</summary>
    [Fact]
    public void APlacedWire_KeepsItsLoop()
    {
        string folder = Directory.CreateTempSubdirectory("crf-loop-").FullName;
        try
        {
            string clay = Path.Combine(folder, "a.clay"), wires = Path.Combine(folder, "a.wBond");
            LayoutPersistence.SaveToFile(clay, new LayoutView());
            Point3[] tall = [.. BondLoop.Tall((0, 0, 381e-6), (-0.64e-3, 0, 281e-6), 0.1e-3, 691e-6).Select(p => new Point3((long)Math.Round(p.X * 1e9), 0, (long)Math.Round(p.Z * 1e9)))];
            var design = new WBondDesign();
            var array = new CircuitRF.WBond.WireArray { Name = "G" };
            array.Wires.Add(new Wire { DiameterNm = 25400, Points = [.. tall] });
            design.Arrays.Add(array);
            WBondIo.WriteFile(wires, design);
            Assert.True(PlacedDerivation.CarryWires(clay, wires, null, []));
            Assert.Equal(tall, WBondIo.ReadFile(wires).Arrays[0].Wires[0].Points);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>A plain die is as high in the circuit's bond wires as it is drawn: its body and the metal on both sides of it.</summary>
    [Fact]
    public void APlainDie_IsAsHighAsItIsDrawn()
    {
        string folder = Directory.CreateTempSubdirectory("crf-die-").FullName;
        try
        {
            var inp = Inputs.Read(new JsonObject());
            inp.DieThick = 0.15e-3;
            string file = Path.Combine(folder, DieTechnology.Of(inp, folder).Ref);
            double drawn = JsonNode.Parse(File.ReadAllText(file))!["Stackup"]!["Layers"]!.AsArray().Where(l => l!["OpenWithLayer"] is null).Sum(l => (double)l!["ThicknessDbu"]!) * 1e-9;
            Assert.Equal(drawn, DieTechnology.Pads(inp), 9);
        }
        finally { Directory.Delete(folder, true); }
    }

    /// <summary>A rematch leaves the design it started from as the equation version; each version comes back as it was left, and a setting both have marks both.</summary>
    [Fact]
    public void TwoVersions_KeepTheirOwn_AndShareTheRest()
    {
        static JsonObject P(string json) => (JsonObject)JsonNode.Parse(json)!;
        string root = Directory.CreateTempSubdirectory("crf-versions-").FullName;
        string? was = Designer.Workspace;
        try
        {
            Designer.Workspace = root;
            Directory.CreateDirectory(Path.Combine(root, "results"));
            File.WriteAllText(Path.Combine(root, "results", "PA_emmod Driven.s2p"), "solve");
            var p = P("""{"version":"Equations","power":{"value":12,"unit":"W","text":"12 W"},"mainVgs":{"value":-3.4,"unit":"V","text":"-3.40 V"},"wires":[{"array":"main series","count":2}],"placeName":"PA","reportOn":"3D EM","dpdOn":"Equations","emMesh":3}""");
            var before = P("""{"form":{"name":"x"},"p12":{"folder":"PA"},"run15":{"f":1},"em3d":{"blocks":{"module":{"key":"K","file":"results/PA_emmod Driven.s2p"}}}}""");
            var after = (JsonObject)before.DeepClone();
            after["module"] = new JsonObject { ["at"] = 1 };
            var set = P("""{"mainVgs":"-3.60 V"}""");
            Versions.Split(p, before, set, after, []);
            Assert.Equal(("3D EM", "PA_3D", "3D EM"), ((string?)set["version"], (string?)set["placeName"], Versions.Now(after)));
            Assert.Null(after["p12"]);       // it has not been placed yet, nor run
            Assert.Equal("results/PA_3D_emmod Driven.s2p", (string?)after["em3d"]!["blocks"]!["module"]!["file"]);
            Assert.True(File.Exists(Path.Combine(root, "results", "PA_3D_emmod Driven.s2p")));

            // the page as circuitRF has it after that reply
            var on3 = (JsonObject)p.DeepClone();
            (on3["version"], on3["placeName"], on3["dpdOn"], on3["mainVgs"]) = ("3D EM", "PA_3D", "3D EM", P("""{"value":-3.6,"unit":"V","text":"-3.60 V"}"""));
            var msg = new JsonObject { ["type"] = "update", ["params"] = on3.DeepClone(), ["state"] = after.DeepClone() };
            Assert.False(Versions.Follow(msg, []));
            msg["params"]!["version"] = "Equations";
            var back = new JsonObject();
            Assert.True(Versions.Follow(msg, back));
            Assert.Equal(("-3.40 V", "PA", null), ((string?)back["mainVgs"], (string?)back["placeName"], (string?)back["reportOn"]));       // what the report shows is one setting for both
            var state = (JsonObject)msg["state"]!.DeepClone();
            state.Remove("versions");
            Assert.True(JsonNode.DeepEquals(before, state));
            // on the equation version a rematch asks first
            Assert.True(Versions.Asks("rematch", msg["state"], []));
            msg["params"]!["version"] = "3D EM";
            Assert.True(Versions.Follow(msg, []));
            Assert.True(JsonNode.DeepEquals(on3, msg["params"]) && JsonNode.DeepEquals(after, msg["state"]));

            Assert.Null(Versions.Retune(on3, after));
            on3["emMesh"] = 4;       // the solves go by that themselves
            Assert.Null(Versions.Retune(on3, after));
            on3["power"] = P("""{"value":15,"unit":"W","text":"15 W"}""");
            var (behind, changed) = Versions.Behind(on3, after);
            Assert.Equal(["Equations", "3D EM"], behind);
            Assert.Equal(["power"], changed);
        }
        finally { Designer.Workspace = was; Directory.Delete(root, true); }
    }

    /// <summary>The comparison of the two says what was not run, and why a design has no DPD on equations; a report of both holds each number as its own report has it.</summary>
    [Fact]
    public void TheComparison_SaysWhatWasNotRun()
    {
        var eq = new Versions.Figures([49.0, 53, 54, 14], null, -53.3, null, new JsonObject { ["Cid"] = "0.9 pF", ["Lid"] = "2 nH" });
        var em = new Versions.Figures([48.2, 50, 51, 13], [49.1, 54.6, 55.9, 14.3], null, -48.7, new JsonObject { ["Cid"] = "0.95 pF", ["Lid"] = "2 nH" });
        var (_, rows, differ) = Versions.Compared(eq, em, 48.95);
        Assert.Equal(["Peak power", "49.0 dBm", "not run", "48.2 dBm", "49.1 dBm"], rows[1]);
        Assert.Equal(["Worst ACLR with DPD", "-53.3 dBc", "not run", "peak 0.8 dB short", "-48.7 dBc"], rows[^1]);
        Assert.Equal([["Cid", "0.9 pF", "0.95 pF"]], differ);

        static JsonObject P(string json) => (JsonObject)JsonNode.Parse(json)!;
        static string[] Row(JsonNode? r) => [.. ((JsonArray)r!).Select(v => (string)v!)];
        var on3 = P("""{"columns":["","3400 MHz","3500 MHz"],"rows":[["Peak","49.1","49.3"],["DPD","-48.7","-"],["Goal","49","49"]]}""");
        var onEq = P("""{"columns":["","3400 MHz","3500 MHz"],"rows":[["Peak","48.2","49.3"],["Goal","49","49"]]}""");
        // wide enough: a column they do not agree on is two
        var wide = ReportBoth.Tables(on3, onEq, 600)!;
        Assert.Equal(["", "3400 MHz\n3D EM-based", "\nEquation-based", "3500 MHz\n3D EM-based", "\nEquation-based"], Row(wide["columns"]));
        Assert.Equal(["Peak", "49.1", "48.2", "49.3", "49.3"], Row(wide["rows"]![0]));
        Assert.Equal(["DPD", "-48.7", "", "-", ""], Row(wide["rows"]![1]));
        // too narrow: a row they do not agree on is two
        Assert.Equal(["Peak, Equation-based", "48.2", "49.3"], Row(ReportBoth.Tables(on3, onEq, 60)!["rows"]![1]));
        // the paths' stability is one figure, whichever of its two names each has it under
        var path = Assert.Single(ReportBoth.Figures([ReportStep.PathFigure(true, 0.05, true)], [ReportStep.PathFigure(true, 3.6, true)]))!;
        Assert.Contains("Equation-based: FAIL", (string?)path["goal"]);
        // a curve that begins over 1 Ω is not under it throughout
        Assert.Equal([null, 1, double.PositiveInfinity], new double[][] { [2, 0.5], [0.5, 2], [0.5, 0.6] }.Select(z => new ReportStep.Curve("", [1, 2], z).Below1));
        // a slide may state its columns in whole numbers
        Assert.Equal([1, 1.4], new JsonArray(1, 1.4).Select(ReportBoth.Share));
        Assert.Equal("y:range=-2:2,step=0.5", ReportBoth.Wider("y:range=-1:2,step=0.5", "y:range=-2:1.5,step=0.5"));
        Assert.Equal("3D EM-based Model: Peak 49.1 dBm. Equation-based Model: Peak 48.2 dBm. One tone.", ReportBoth.Sentences("Peak 49.1 dBm. One tone.", "Peak 48.2 dBm. One tone."));
    }

    /// <summary>What the layout against its schematic found, by kind; nothing found is a nought, never an empty cell.</summary>
    [Fact]
    public void TheLayoutsErrors_AreSaidByKind()
    {
        var lvs = new System.Text.Json.Nodes.JsonObject { ["errors"] = 12, ["warnings"] = 0, ["errorKinds"] = new System.Text.Json.Nodes.JsonObject { ["lvs.net.open"] = 11, ["lvs.part.copper-short"] = 1 }, ["warningKinds"] = new System.Text.Json.Nodes.JsonObject() };
        Assert.Equal("11 net open, 1 part copper short", ReportStep.Found(lvs, "error"));
        Assert.Equal("0", ReportStep.Found(lvs, "warning"));
    }
}
