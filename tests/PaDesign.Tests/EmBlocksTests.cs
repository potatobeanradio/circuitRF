using System.Numerics;
using System.Text.Json.Nodes;

namespace CircuitRF.PaDesign.Tests;

/// <summary>The bench on 3D results: which net each solved port is put on.</summary>
public sealed class EmBlocksTests
{
    private const string Bench = """
        define Die (G D S)
          C:C1 G D C=1 pF
        end Die
        define Prod (IN1 OUT1)
          parameters Vg=-3 V
          MLIN:TL1 IN1 g W=4 mm L=1 mm
          Die:XM1 g d 0
          MLIN:TL2 d OUT1 W=4 mm L=1 mm
        end Prod
        define DA_board (RF OUT)
          C:C1 RF a C=10 pF Footprint=smt:0603
          MLIN:TI a in W=2 mm L=5 mm
          Prod:XP in o
          MLIN:TO o b W=5 mm L=5 mm
          C:C2 b OUT C=20 pF Footprint=smt:0603
        end DA_board
        DA_board:X1 1 2
        """;

    private static string Line(string cnl, string start) => cnl.Split('\n').Single(l => l.TrimStart().StartsWith(start, StringComparison.Ordinal)).Trim();

    [Fact]
    public void EachSolvedPort_IsOnItsPinOrPad_AndEachChipOnAPortOfItsOwn()
    {
        string split = EmBlocks.On(Bench, "Prod", "DA_board", new Dictionary<string, (string, IReadOnlyList<string>)>
        {
            ["package"] = ("p.s4p", ["P1", "P2", "XM1.D", "XM1.G"]), ["input"] = ("i.s3p", ["P1", "P2", "C1"]), ["output"] = ("o.s3p", ["P1", "P2", "C2"]),
        });
        Assert.Equal("SnP:EMP IN1 OUT1 d g NumPorts=4 File=\"p.s4p\" InterpDomain=\"RI\"", Line(split, "SnP:EMP"));
        Assert.Equal("SnP:EMI RF in at_c1 NumPorts=3 File=\"i.s3p\" InterpDomain=\"RI\"", Line(split, "SnP:EMI"));
        Assert.Equal("SnP:EMO OUT o at_c2 NumPorts=3 File=\"o.s3p\" InterpDomain=\"RI\"", Line(split, "SnP:EMO"));
        Assert.Equal("C:C2 at_c2 0 C=20 pF", Line(split, "C:C2"));
        Assert.DoesNotContain("MLIN", split, StringComparison.Ordinal);

        // both sides in one solve, as under a shield: the board's own pins, then the leads, the input's first
        string both = EmBlocks.On(Bench, "Prod", "DA_board", new Dictionary<string, (string, IReadOnlyList<string>)> { ["package"] = ("p.s4p", ["P1", "P2", "XM1.D", "XM1.G"]), ["boards"] = ("s.s6p", ["P1", "P2", "P3", "P4", "C1", "C2"]) });
        Assert.Equal("SnP:EMS RF OUT in o at_c1 at_c2 NumPorts=6 File=\"s.s6p\" InterpDomain=\"RI\"", Line(both, "SnP:EMS"));

        string whole = EmBlocks.On(Bench, "Prod", "DA_board", new Dictionary<string, (string, IReadOnlyList<string>)> { ["whole"] = ("b.s6p", ["P1", "P2", "C1", "C2", "XP/XM1.G", "XP/XM1.D"]) });
        Assert.Equal("SnP:EMB RF OUT at_c1 at_c2 xp_g xp_d NumPorts=6 File=\"b.s6p\" InterpDomain=\"RI\"", Line(whole, "SnP:EMB"));
        Assert.Equal("Prod:XP xp_g xp_d", Line(whole, "Prod:XP"));
        Assert.DoesNotContain("MLIN", whole, StringComparison.Ordinal);
    }

    /// <summary>What the solve holds already is not added beside it: a line on a die of its own is left out, and each pad's plate is taken off.</summary>
    [Fact]
    public void ALineOnADie_AndThePadsPlates_AreInTheSolveOnce()
    {
        string bench = "define Bar (A B)\n  MLIN:T A B W=0.5 mm L=1 mm\nend Bar\n" + Bench.Replace("  Die:XM1 g d 0\n", "  Die:XM1 g e 0\n  Bar:TIM e d\n", StringComparison.Ordinal);
        string on = EmBlocks.On(bench, "Prod", null, new Dictionary<string, (string, IReadOnlyList<string>)> { ["package"] = ("p.s6p", ["P1", "P2", "XM1.D", "XM1.G", "TIM.A", "TIM.B"]) },
            new Dictionary<string, double> { ["Die.G"] = 0.5e-12, ["Bar.A"] = 1e-12 });
        Assert.DoesNotContain("Bar:TIM", on, StringComparison.Ordinal);
        Assert.Equal("C:EMCXM1G g 0 C=-5E-13", Line(on, "C:EMC"));

        // fed by sheets at its lines' ends, the package holds its 1 mm lines: an open end comes off beside a line model
        on = EmBlocks.On(Bench, "Prod", null, new Dictionary<string, (string, IReadOnlyList<string>)> { ["package"] = ("p.s2p", ["P1", "P2"]) }, null, new EmPlan(false, 0, 0, 0.5e-3, 3.66), true);
        // -0.1737 mm of a 4 mm line, as a pi; the end's own surplus of capacitance is on the board's side
        Assert.StartsWith("L:EMLTL2 d OUT1 L=-2.0", Line(on, "L:EMLTL2"), StringComparison.Ordinal);
        double inner = Farads("C:EMCTL2 d 0"), outer = Farads("C:EMETL2 OUT1 0");
        Assert.InRange(inner, -4e-14, -2e-14);
        Assert.InRange(outer - inner, -6.1e-14, -6.0e-14);
        double Farads(string part) => double.Parse(Line(on, part).Split("C=")[^1], System.Globalization.CultureInfo.InvariantCulture);

        // a 0.9 x 1.65 mm pad on 0.1 mm of silicon carbide, which a solve gave 1.43 pF
const string Clay = """{"Pins":[{"Name":"T","X":0,"Y":0,"Layer":{"Layer":1,"Datatype":0}}],"Shapes":[{"$type":"Rect","X1":-450000,"Y1":-825000,"X2":450000,"Y2":825000,"Layer":{"Layer":1,"Datatype":0}}]}""";
        var cap = new PlacedCell("Cap", "part", "", new Dictionary<string, string>()) { Files = new Dictionary<string, string> { ["Cap.clay"] = Clay } };
        Assert.InRange(EmBlocks.Plates([cap], 0.1e-3, 9.7)["Cap.T"], 1.35e-12, 1.6e-12);
    }

    /// <summary>A result file another design's solve has written over is not the block's own any more; one recorded before stamps were kept is taken as it is.</summary>
    [Fact]
    public void AResultWrittenOverByAnotherRun_IsNotTheBlocksOwn()
    {
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, "! circuitRF-EM setup: A\n! circuitRF-EM stamp: 2-b\n# Hz S RI R 50\n");
            Assert.True(Plugin.EmStep.Own(new JsonObject { ["stamp"] = "! circuitRF-EM stamp: 2-b" }, file));
            Assert.False(Plugin.EmStep.Own(new JsonObject { ["stamp"] = "! circuitRF-EM stamp: 1-a" }, file));
            Assert.True(Plugin.EmStep.Own([], file));
        }
        finally { File.Delete(file); }
    }

    /// <summary>A board's half and a leadless package at 1.6 heights of the board at metal, a flanged package at a quarter: each solved on two meshes.</summary>
    [Fact]
    public void EverySetup_IsSolvedOnTwoMeshes_WithItsWallsClearOfTheMetal()
    {
        var plan = new EmPlan(false, 10.85e9, 3e9, 0.508e-3, 3.66);
        var edges = EmBlocks.Edges(EmBlocks.Setup(plan, 2.14e9, [], "XMin", "ZMax"), plan);
        Assert.Equal(1.6, (double)edges["EMerge"]!["MeshExtrapolation"]!);
        Assert.Equal(1.6, (double)EmBlocks.Twice(EmBlocks.Setup(plan, 2.14e9, []))["EMerge"]!["MeshExtrapolation"]!);
        Assert.InRange((double)edges["EMerge"]!["EdgeRefinement"]! * 0.2 * 299792458 / 3e9 / Math.Sqrt(3.66), 0.8e-3, 0.83e-3);
        Assert.Equal(10000, (int)edges["AirBox"]!["XMin"]!["PaddingUm"]!);
        Assert.Equal("Row", (string)edges["BondWires"]!);
    }

    /// <summary>The final solve, wires as drawn, is of the metal and not of what the quick solve makes of its wires: another pick for that leaves it valid, another drawing does not.</summary>
    [Fact]
    public void AFinalSolve_SurvivesAnotherQuickWireType_ButNotAnotherDrawing()
    {
        static string Key(string wires, string port = "1") => Plugin.EmStep.FinalKey([("P.c3d", System.Text.Encoding.UTF8.GetBytes($"{{\"Ports\":[{port}],\"Setups\":[{{\"Name\":\"Driven\"{wires}}}]}}"))]);
        Assert.Equal(Key(",\"BondWires\":\"Row\""), Key(",\"BondWires\":\"Ribbon\""));
        Assert.Equal(Key(""), Key(",\"BondWires\":\"Row\""));
        Assert.NotEqual(Key(",\"BondWires\":\"Row\""), Key(",\"BondWires\":\"Row\"", "2"));
    }

    /// <summary>A layout placed again keeps the generated cells of before, which the same design placed in a new folder never had: one geometry, one key. A result
    /// kept under a key of before that rule stays valid.</summary>
    [Fact]
    public void AGeneratedCellNothingUses_IsNotGeometry()
    {
        static string Layout(string kept, string at = "0") => $"{{\"PCellSnapshots\":{{{kept}}},\"Instances\":[{{\"CellRef\":\"../.generated-cells/MLIN_a\",\"X\":{at}}}]}}";
        const string A = "\"MLIN_a\":{\"L\":1.50}", Old = "\"MLIN_b\":{\"L\":2}";
        static string G(string text, bool then = false) => Plugin.EmStep.Geometry("P.clay", System.Text.Encoding.UTF8.GetBytes(text), then);
        Assert.Equal(G(Layout(A)), G(Layout(Old + "," + A)));
        Assert.NotEqual(G(Layout(A)), G(Layout(A, "1")));
        Assert.NotEqual(G(Layout(A)), G(Layout("\"MLIN_a\":{\"L\":1.6}")));
        static bool Is(string kept, string now) => Plugin.EmStep.Is(new System.Text.Json.Nodes.JsonObject { ["key"] = kept }, now);
        Assert.True(Is("AA+BB", "CC+DD|AA+BB") && Is("AA", "CC+DD|AA+BB") && Is("CC+DD|XX+YY", "CC+DD|AA+BB"));
        Assert.False(Is("AA+XX", "CC+DD|AA+BB") || Is("XX", "CC+DD|AA+BB"));
    }

    /// <summary>A quick solve less what the last quick one had over its final is the final again, at 0 Hz too, where metal is a short.</summary>
    [Fact]
    public void ADifferenceHeld_MakesTheFinalOfTheQuick()
    {
        static string[] File(string dc, string rf) => ["! header", "# GHz S RI R 50", "0 " + dc, "2 " + rf];
        string[] quick = File("0 0 1 0 1 0 0 0", "0.2 -0.5 0.6 0.3 0.6 0.3 -0.1 0.4"), final = File("0 0 1 0 1 0 0 0", "0.1 -0.4 0.7 0.2 0.7 0.2 -0.2 0.3");
        double[] Of(string text) => [.. text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(6).Select(v => double.Parse(v, System.Globalization.CultureInfo.InvariantCulture))];
        double[] want = Of(string.Join(' ', final).Replace("! header ", "")), got = Of(EmBlocks.Less(quick, EmBlocks.Less(quick, final)!.Split('\n'))!);
        Assert.Equal(want.Length, got.Length);
        for (int i = 0; i < want.Length; i++) if (want[i] != 2 && want[i] != 0) Assert.Equal(want[i], got[i], 9);
    }

    /// <summary>What a solve has beside its line models: taken away from the solve in parallel, it leaves the models.</summary>
    [Fact]
    public void Beside_TakenFromTheSolve_LeavesTheModels()
    {
        Complex[,] solve = { { new(0.2, -0.5), new(0.6, 0.3) }, { new(0.6, 0.3), new(-0.1, 0.4) } }, model = { { new(0.1, -0.4), new(0.7, 0.2) }, { new(0.7, 0.2), new(-0.2, 0.3) } };
        var back = EmBlocks.Beside(solve, EmBlocks.Beside(solve, model));
        for (int i = 0; i < 2; i++) for (int j = 0; j < 2; j++) Assert.Equal(0, (back[i, j] - model[i, j]).Magnitude, 12);
    }

    /// <summary>A pair of loops resized beside the solved block has the inductances asked for, seen from the block's ports.</summary>
    [Fact]
    public void Resized_GivesTheLoopsTheirNewInductances()
    {
        const double L1 = 1.1e-9, L2 = 0.75e-9, M = 0.26e-9, By1 = 0.85, By2 = 1.2;
        string cnl = EmBlocks.Resized("define P (O)\n  SnP:EMP d O c NumPorts=3 File=\"p.s3p\"\nend P", ["XM1.D", "P1", "CSM.T"], [new("XM1.D", "P1", "CSM.T", L1, L2, M)], [By1, By2]);
        double Y(string name, string from, string to)
        {
            Assert.StartsWith($"L:EML0{name} {from} em0{name} L=", Line(cnl, "L:EML0" + name), StringComparison.Ordinal);
            Assert.Equal($"R:EMR0{name} em0{name} {to} R=0.01", Line(cnl, "R:EMR0" + name));
            return 1 / double.Parse(Line(cnl, "L:EML0" + name).Split("L=")[1], System.Globalization.CultureInfo.InvariantCulture);
        }
        double s = Y("S", "d", "O"), p = Y("P", "d", "c"), x = Y("X", "O", "c"), det = L1 * L2 - M * M;
        // the block's own inverse inductances and the added ones, turned back into a loop matrix
        double y11 = L2 / det + s + x, y22 = L1 / det + p + x, y12 = -M / det - x, d = y11 * y22 - y12 * y12;
        Assert.Equal(L1 * By1, y22 / d, 1e-15);
        Assert.Equal(L2 * By2, y11 / d, 1e-15);
        Assert.Equal(M * Math.Sqrt(By1 * By2), -y12 / d, 1e-15);

        // one with no chip beside it takes one number, and the pair after it the next two
        cnl = EmBlocks.Resized("define P (O)\n  SnP:EMP d O c NumPorts=3 File=\"p.s3p\"\nend P", ["XM1.D", "P1", "CSM.T"], [new("CSM.T", "P1", null, L2, 0, 0), new("XM1.D", "P1", "CSM.T", L1, L2, M)], [0.7, 1, 1]);
        Assert.Equal(0.7 * L2, 1 / (1 / L2 + Y("S", "c", "O")), 1e-15);
        Assert.EndsWith("L=0.001", Line(cnl, "L:EML1S"), StringComparison.Ordinal);
    }

    /// <summary>A whole solve on its models: board, leads and wires under the solve's ports, the parts out, and a loop still where a rematch can turn it.</summary>
    [Fact]
    public void AWholeSolve_HasItsModels_WithTheWiresToTurn()
    {
        const string Bench = "define Die (D)\n  R:R1 D 0 R=1\nend Die\ndefine P (OUT)\n  parameters F=1\n  Die:XM1 d\n  wBond:W1 d l\n  MLIN:TL l OUT W=1 mm L=1 mm\nend P\n"
            + "define B (RF)\n  P:XP o\n  MLIN:T1 o m W=1 mm L=2 mm\n  SRLC:C1 m g R=0 L=1e-9 C=1e-12 Footprint=smt:0402\n  VIAGND:V1 g\n  MLIN:T2 m RF W=1 mm L=3 mm\nend B\n";
        string text = EmBlocks.ModelledWhole(Bench, "P", "B", ["P1", "C1", "XP/XM1.D"], new EmPlan(true, 0, 0, 0.508e-3, 3.66), "M")!;
        Assert.Contains("define M_metal (OUT d)", text, StringComparison.Ordinal);
        Assert.Contains("define M (RF at_c1 xp_d)", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Die:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("SRLC", text, StringComparison.Ordinal);
        Assert.Equal("M_metal:EMP o xp_d", Line(text, "M_metal:EMP"));
        Assert.StartsWith("L:EML0S xp_d em0S L=", Line(EmBlocks.Resized(text, EmBlocks.Metal(Bench, "P", "M_metal")!.Value.Ports, [new("XM1.D", "P1", null, 1e-9, 0, 0)], [0.8]), "L:EML0S"), StringComparison.Ordinal);
        // the package on its own models: the same parts, its metal one cell deeper
        var apart = EmBlocks.Apart(Bench, "P", "M_metal")!.Value;
        Assert.StartsWith("L:EML0S ", Line(EmBlocks.Resized(apart.Bench, apart.Ports, [new("XM1.D", "P1", null, 1e-9, 0, 0)], [0.8]), "L:EML0S"), StringComparison.Ordinal);
        string[] Items(string cnl) => [.. cnl.Split('\n').Where(l => l.StartsWith("  ", StringComparison.Ordinal) && !l.Contains(":EMP ", StringComparison.Ordinal) && !l.StartsWith("  parameters", StringComparison.Ordinal)).Order()];
        Assert.Equal(Items(Bench), Items(apart.Bench));
    }

    /// <summary>A gate row's count goes into the gate rows' table: the drain row with the same row number keeps its own, or the output network changes under Tune.</summary>
    [Fact]
    public void AGateRowsCount_LeavesTheDrainRowsAlone()
    {
        var inp = new Plugin.Inputs { Wires = [("main series", 1, 2, 1), ("peaking series", 3, 2, 1)], InParts = [("main", 2.5e-12, 2, 2, 0, 0), ("peaking", 4e-12, 3, 2, 0, 0)] };
        Plugin.Networks.SetCount(inp, "main gate", 4);
        Assert.Equal([1, 3], inp.Wires.Select(r => r.Count));
        Assert.Equal([4, 3], inp.InParts.Select(r => r.Count));
        Plugin.Networks.SetCount(inp, "peaking series", 5);
        Assert.Equal([1, 5], inp.Wires.Select(r => r.Count));
    }

    /// <summary>A view whose mesh, solver or sweep was changed by hand after Place still is the design as placed, so it can be rematched; one with a port moved or other wires is not.</summary>
    [Fact]
    public void AMeshSetByHand_IsStillTheDesignAsPlaced()
    {
        string root = Directory.CreateTempSubdirectory("crf-mesh-").FullName;
        try
        {
            string At(string ext, string sub) => Path.Combine(Directory.CreateDirectory(Path.Combine(root, "Amp_board", sub)).FullName, "Amp_board" + ext);
            string view = At(".c3d", "3d"), netlist = At(".cnl", "schematic");
            string View(double x, double edge, string stop, string wires) =>
                $$$"""{"Ports": [{"Name": "P1", "X": {{{x}}}}], "Look": {"Zoom": {{{edge}}}}, "Setups": [{"Name": "Driven", "Frequency": {"StopExpr": "{{{stop}}}"}, "BondWires": "{{{wires}}}", "EMerge": {"EdgeRefinement": {{{edge}}}}}]}""";
            Directory.CreateDirectory(Path.Combine(root, "Amp_pkg"));
            File.WriteAllText(netlist, ""); File.SetLastWriteTimeUtc(netlist, DateTime.UtcNow.AddMinutes(-5));
            File.WriteAllText(view, View(1, 1, "10", "Round"));
            var block = new EmBlock("whole", "Amp_board", "Board, package and wires");
            var state = new JsonObject { ["p12"] = new JsonObject { ["drawn"] = new JsonObject { ["Amp_board"] = "k" } }, ["em3d"] = new JsonObject { ["shapes"] = new JsonObject { ["Amp_board"] = Plugin.EmStep.Shape(view) + "|k" } } };
            bool Passes(string text) { File.WriteAllText(view, text); return Plugin.EmStep.OnlyMesh(root, block, "Amp_pkg", state); }
            Assert.True(Passes(View(1, 2, "8", "Round")));
            Assert.False(Passes(View(3, 2, "8", "Round")));
            Assert.False(Passes(View(1, 2, "8", "Row")));
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>A result's geometry is every drawing under the view: a line's layout two cells down is one of them, a generated cell is not. A port taken out of the view is named.</summary>
    [Fact]
    public void ASolveStandsOnEveryDrawingUnderItsView()
    {
        string root = Directory.CreateTempSubdirectory("crf-under-").FullName;
        try
        {
            string Put(string cell, string file, params string[] holds)
            {
                string path = Path.Combine(root, cell, file);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, string.Concat(holds.Select(h => $"{{\"CellRef\": \"{h}\"}}\n")));
                return path;
            }
            string view = Put("Amp", "3d/Amp.c3d", ".."), amp = Put("Amp", "layout/Amp.clay", "../../Pkg"), pkg = Put("Pkg", "layout/Pkg.clay", "../../Line", "../../.generated-cells/M"), wires = Put("Pkg", "layout/Pkg.wBond"), line = Put("Line", "layout/Line.clay");
            Put(".generated-cells/M", "layout/M.clay");
            Assert.Equal(new[] { amp, pkg, wires, line }.Order(), Plugin.EmStep.Under(view).Order());
            // what an array lands on is for the circuit's wires: the solve is of the same metal
            File.WriteAllText(wires, "{\"Name\": \"G1\",\n  \"Wires\": [1]}");
            string plain = Plugin.EmStep.Geometry(wires);
            File.WriteAllText(wires, "{\"Name\": \"G1\",\n  \"StartLanding\": \"DieOrChip\",\n  \"StartLandingNm\": 100000,\n  \"Wires\": [1]}");
            Assert.Equal(plain, Plugin.EmStep.Geometry(wires));
            File.WriteAllText(wires, "{\"Name\": \"G1\",\n  \"Wires\": [2]}");
            Assert.NotEqual(plain, Plugin.EmStep.Geometry(wires));
        }
        finally { Directory.Delete(root, true); }

        const string Bench = "define Die (G D S)\n  R:R1 D 0 R=1\nend Die\ndefine Ln (A B)\n  MLIN:T A B W=1 mm L=1 mm\nend Ln\ndefine P (IN OUT)\n  Die:XM1 g d 0\n  Ln:TIM a b\n  wBond:W1 d a g IN b OUT\nend P\n";
        Assert.Equal(["P2", "XM1.D"], EmBlocks.Missing(Bench, "P", null, ["P1", "XM1.G", "TIM.A", "TIM.B"]));
        Assert.Equal(["P1", "P2", "XM1.G", "XM1.D", "TIM.A", "TIM.B"], EmBlocks.Metal(Bench, "P", "M")!.Value.Ports);
        // run by itself, the metal needs the line it keeps
        Assert.Equal("define Ln (A B)\n  MLIN:T A B W=1 mm L=1 mm\nend Ln\n", EmBlocks.Uses(Bench, EmBlocks.Metal(Bench, "P", "M")!.Value.Cell));
    }

    /// <summary>Place names the 3D benches it does not write: they belong to an earlier design. The boards that a solve is made from are not among them.</summary>
    [Fact]
    public void BenchesOnAnEarlierSolve_AreNamed()
    {
        string root = Directory.CreateTempSubdirectory("crf-left-").FullName;
        try
        {
            foreach (string c in new[] { "D_board", "D_emin", "D_emout", "D_em", "D_emamp", "D_em_driveup", "D_pkg_em" }) Directory.CreateDirectory(Path.Combine(root, c));
            Assert.Equal(["D_em", "D_em_driveup", "D_emamp", "D_pkg_em"], Plugin.EmStep.Left3d(root, ["D_board", "D_emin", "D_emout"]));
            Assert.Empty(Plugin.EmStep.Left3d(root, ["D_em", "D_emamp", "D_em_driveup", "D_pkg_em"]));
        }
        finally { Directory.Delete(root, true); }
    }
}
