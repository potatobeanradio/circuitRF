// ================================================================
//  ThermalInterfacesBlocksTests.cs — brief-em3d-76's design-side gates: which contact resistance applies (gate 1's
//  technology-pair and override half), the effective block's arithmetic and its A/B run (gate 4), a two-step submodel
//  of S5 (gate 5), and symmetry (gate 6). The solver's own gates 1–3 are tests/Thermal.Tests/InterfaceGateTests.
// ================================================================

using System.Globalization;
using System.Text.RegularExpressions;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Thermal;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine.Em3d;
using CircuitRF.Ui.Tests.Em3d;
using RfCore.Data;
using Xunit;
using Xunit.Abstractions;

namespace CircuitRF.Ui.Tests.ThreeD;

public sealed class ThermalInterfacesBlocksTests(ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-th76-" + Guid.NewGuid().ToString("N")[..12]);

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private const long Um = 1000;   // DBU per µm

    // ── gate 1: the technology's pair applies; an override replaces it for one contact only ──────────────

    [Fact]
    public void Gate1_TheTechnologysPairApplies_AndAnOverrideReplacesItForOneContactOnly()
    {
        var tech = new Technology
        {
            Name = "t",
            ThermalInterfaces = [new TechThermalInterface { MaterialA = "SiC", MaterialB = "GaN", ResistanceM2KW = 1e-8, Source = "a paper" }],
        };
        var contacts = ThermalContacts.Resolve(
            [("die1", "GaN@85"), ("die2", "GaN"), ("sub", "SiC"), ("lid", "Copper")],
            [new C3dContactResistance { Between = ["sub", "die2"], ResistanceM2KW = 5e-8 }], tech);
        Assert.Equal(2, contacts.Count);
        var one = contacts.Single(c => c.SolidA == "die1");
        var two = contacts.Single(c => c.SolidA == "die2");
        Assert.Equal(("die1", "sub", 1e-8), (one.SolidA, one.SolidB, one.ResistanceM2KW));
        Assert.Contains("'SiC' / 'GaN'", one.Source);
        Assert.Equal(("die2", "sub", 5e-8), (two.SolidA, two.SolidB, two.ResistanceM2KW));
        Assert.Contains("override", two.Source);
    }

    /// <summary>Two dies on one flange, the technology's Die/Copper pair on both contacts and an override on one: the run
    /// names both, and the overridden die runs hotter by about ΔR″·P/A — the average jump over its contact.</summary>
    [GmshFact]
    public void Gate1_TheRun_AppliesThePairAndTheOverride_AndTheOverriddenDieRunsHotter()
    {
        string ws = Workspace(interfaces: [new TechThermalInterface { MaterialA = "Die", MaterialB = "Copper", ResistanceM2KW = 1e-5 }]);
        var setup = Thermal("Hot", new CemThermal
        {
            Boundaries = [Fixed("flange/zmin")],
            Measures = ["dT = Tavg(d2) - Tavg(d1)"],
            Mesh = new CemThermalMesh { SizeFromSources = 2 },
        });
        var doc = new C3dDocument
        {
            Objects = [Box("flange", "Copper", 0, 0, 0, 2000, 2000, 300), Box("die1", "Die", 200, 200, 300, 600, 600, 100),
                       Box("die2", "Die", 1200, 1200, 300, 600, 600, 100)],
            HeatSources = [Sheet("h1", 300 + 100, 200, 200, 600, 600, "1"), Sheet("h2", 300 + 100, 1200, 1200, 600, 600, "1")],
            Probes = [new C3dProbe { Name = "d1", Solid = "die1" }, new C3dProbe { Name = "d2", Solid = "die2" }],
            ContactResistances = [new C3dContactResistance { Between = ["die2", "flange"], ResistanceM2KW = 3e-5 }],
            Setups = [EmSetupPersistence.ToEmbedded(setup)],
        };
        var run = Run(ws, doc, "Hot");
        string notes = string.Join("\n", run.Notes ?? []);
        output.WriteLine(notes);
        Assert.Contains("Interface resistances in force", notes);
        Assert.Contains("'flange' | 'die1': 1E-05 m²·°C/W from the technology's pair 'Die' / 'Copper'", notes);
        Assert.Contains("'flange' | 'die2': 3E-05 m²·°C/W from the document's ContactResistances override", notes);
        double dT = run.Data!["dT"].RealValues[0], expected = 2e-5 * 1 / (600e-6 * 600e-6);
        output.WriteLine($"die2 − die1 = {dT:F3} K; ΔR″·P/A = {expected:F3} K");
        Assert.InRange(dT, 0.9 * expected, 1.1 * expected);
    }

    /// <summary>A sheet hanging half off its die runs, saying so, and puts its whole power into the half on the die: the die
    /// heats as it does under the sheet cut to the die's edge.</summary>
    [GmshFact]
    public void ASheetPartlyOverAir_PutsItsWholePowerIntoThePartOnTheDie()
    {
        string ws = Workspace();
        var setup = Thermal("Hot", new CemThermal { Boundaries = [Fixed("flange/zmin")], Measures = ["T = Tavg(d)"] });
        var doc = new C3dDocument
        {
            Objects = [Box("flange", "Copper", 0, 0, 0, 2000, 2000, 300), Box("die", "Die", 200, 200, 300, 600, 600, 100)],
            HeatSources = [Sheet("h", 400, 500, 200, 600, 600, "1")],                // x 500..1100: the die ends at 800
            Probes = [new C3dProbe { Name = "d", Solid = "die" }],
            Setups = [EmSetupPersistence.ToEmbedded(setup)],
        };
        var overhung = Run(ws, doc, "Hot");
        Assert.Contains(overhung.Warnings ?? [], w => w.Contains("About 50 % of heat source 'h' lies on no solid"));
        doc.HeatSources = [Sheet("h", 400, 500, 200, 300, 600, "1")];             // cut to the die's edge
        var cut = Run(ws, doc, "Hot");
        double a = overhung.Data!["T"].RealValues[0], b = cut.Data!["T"].RealValues[0];
        output.WriteLine($"die: {a:F4} °C overhung, {b:F4} °C cut to the edge");
        Assert.Equal(b - 25, a - 25, 0.01 * (b - 25));
    }

    // ── gate 4: the effective block ──────────────────────────────────────────────────────────────────────

    /// <summary>R-em3d76-2b by hand: a 200 µm dielectric layer (5 % copper barrels, 5 % bores, k_d 0.3) under a 35 µm plane
    /// (85 % copper, 15 % holes). Every number below was worked on paper from the header's formulas.</summary>
    [Fact]
    public void Gate4_TheMixture_IsTheHandCheckedArithmetic()
    {
        var dielectric = new EffectiveLayer("core", 200e-6, 0.05, 390, 0.90, 0.3);
        var plane = new EffectiveLayer("plane", 35e-6, 0.85, 390, 0, 0);
        // dielectric: k_z = 0.05·390 + 0.9·0.3 = 19.77; matrix 0.3, inclusions φ = 0.1 at k_i = 0.05·390/0.1 = 195:
        //             k_xy = 0.3·(195.3 + 0.1·194.7)/(195.3 − 0.1·194.7) = 0.3·214.77/175.83
        Assert.Equal(19.77, ThermalEffectiveBlocks.LayerK(dielectric).KZ, 1e-12);
        Assert.Equal(0.3 * 214.77 / 175.83, ThermalEffectiveBlocks.LayerK(dielectric).KXy, 1e-12);
        // plane: k_z = 0.85·390 = 331.5; copper matrix with void holes φ = 0.15: k_xy = 390·0.85/1.15
        Assert.Equal(331.5, ThermalEffectiveBlocks.LayerK(plane).KZ, 1e-12);
        Assert.Equal(390 * 0.85 / 1.15, ThermalEffectiveBlocks.LayerK(plane).KXy, 1e-12);
        // stacked: k_z = 235 / (200/19.77 + 35/331.5), series; k_xy = (200·k_xy,1 + 35·k_xy,2)/235, parallel
        var mix = ThermalEffectiveBlocks.Mix([dielectric, plane]);
        Assert.Equal(22.9898133283178, mix.KZ, 1e-9);
        Assert.Equal(43.24433306222587, mix.KXy, 1e-9);
    }

    /// <summary>
    /// A flange on a board with a 4 × 4 field of plated vias over a copper sink, solved with the vias drawn and with an
    /// effective block over the field. The flange temperatures are REPORTED (an approximation has no tolerance gate); the
    /// block's mesh must be smaller (a counter). The block may cut only board material: over the flange it is refused.
    /// </summary>
    [GmshFact]
    [Trait("Category", "Benchmark")]     // ~5 s: two Gmsh meshes of the via field
    public void Gate4_AViaField_ExplicitAndAsABlock_TheBlocksMeshIsSmaller()
    {
        string ws = Workspace();
        WriteBoard(ws);
        var doc = new C3dDocument { Instances = [new C3dInstance { Name = "U1", CellRef = "../../Board", View = C3dInstanceView.Layout }] };
        string path = WriteC3d(ws, doc);
        var e0 = C3dElaborator.ElaborateOnce(doc, path, null);
        Assert.True(e0.Ok, string.Join(" ", e0.Refusals));
        long z0 = (long)Math.Round(e0.Solids.Min(s => Em3dProblem.Bounds(s.Primitive).Z0) * 1e9);   // DBU
        long z1 = (long)Math.Round(e0.Solids.Max(s => Em3dProblem.Bounds(s.Primitive).Z1) * 1e9);
        output.WriteLine($"board: z {z0 / 1000.0} to {z1 / 1000.0} µm, {e0.Solids.Count(s => e0.Origins.TryGetValue(s.Name, out var o) && o.Kind == Em3dObjectKind.Via)} vias");

        var setup = Thermal("Hot", new CemThermal
        {
            Boundaries = [Fixed("sink/zmin")],
            Measures = ["Tf = Tavg(flange_T)"],
            // first order and one element through the thinnest copper: the counter, not the accuracy, is what this gates, and the
            // explicit field at second order is ~320,000 tetrahedra and minutes (RESOLVED records that run's numbers)
            Mesh = new CemThermalMesh { MinThroughThickness = 1, Order = 1 },
        });
        doc.Objects = [BoxDbu("flange", "Copper", 500 * Um, 500 * Um, z1, 2000 * Um, 2000 * Um, 500 * Um),
                       BoxDbu("sink", "Copper", 0, 0, z0 - 300 * Um, 3000 * Um, 3000 * Um, 300 * Um)];
        doc.HeatSources = [Sheet("fet", 0, 1250, 1250, 500, 500, "2", offsetDbu: z1 + 500 * Um)];
        doc.Probes = [new C3dProbe { Name = "flange_T", Face = ["flange/zmin"], Stat = C3dProbeStat.Avg }];
        doc.EffectiveBlocks = [new C3dEffectiveBlock { Name = "vias", Min = new(500 * Um, 500 * Um, z0), Size = new(2000 * Um, 2000 * Um, z1 - z0) }];
        doc.Setups = [EmSetupPersistence.ToEmbedded(setup)];

        var explicitRun = Run(ws, doc, "Hot");
        doc.EffectiveBlocks[0].Enabled = true;
        var blockRun = Run(ws, doc, "Hot");
        int Tets(EmRunResult r) => int.Parse(Regex.Match(string.Join("\n", r.Notes ?? []), @"The mesh: ([\d,]+) tetrahedra").Groups[1].Value,
                                             NumberStyles.AllowThousands, CultureInfo.InvariantCulture);
        double tExplicit = explicitRun.Data!["Tf"].RealValues[0], tBlock = blockRun.Data!["Tf"].RealValues[0];
        output.WriteLine(string.Join("\n", blockRun.Notes!.Where(n => n.Contains("Effective block"))));
        output.WriteLine($"explicit: {Tets(explicitRun):N0} tetrahedra, flange {tExplicit:F4} °C; block: {Tets(blockRun):N0} tetrahedra, " +
                         $"flange {tBlock:F4} °C; difference {tBlock - tExplicit:+0.0000;-0.0000} K of a {tExplicit - 25:F4} K rise " +
                         $"({100 * (tBlock - tExplicit) / (tExplicit - 25):+0.00;-0.00} %)");
        Assert.True(Tets(blockRun) < Tets(explicitRun), "the block's mesh is not smaller");

        // over the flange: refused, naming it
        doc.EffectiveBlocks[0].Size = new(2000 * Um, 2000 * Um, z1 - z0 + 100 * Um);
        var refused = Run(ws, doc, "Hot");
        Assert.Equal(EmRunStatus.Refused, refused.Status);
        Assert.Contains("cuts through 'flange'", refused.Error);
    }

    /// <summary>
    /// The block measures each layer's phases exactly: the board's plated vias (300 µm drill, 50 µm wall, so a 100 µm bore) in
    /// a 2 mm square over the field. In a plane the bores are the void and the rest copper; in the laminate the barrels' annuli
    /// are copper, the bores void and the rest laminate. Each solid's area is what no outranking solid takes, in one difference.
    /// </summary>
    [Fact]
    public void Gate4_TheBlocksPhases_AreTheViaFieldsAnnulusArithmetic()
    {
        string ws = Workspace();
        WriteBoard(ws);
        var (doc, e, path) = BoardDocument(ws);
        var b = new C3dEffectiveBlock { Name = "vias", Min = new(500 * Um, 500 * Um, Z(e, 0)), Size = new(2000 * Um, 2000 * Um, Z(e, 1) - Z(e, 0)), Enabled = true };
        var low = ThermalEffectiveBlocks.Lower(doc, e, b, e.Technology!, 1, out string? why);
        Assert.True(low is not null, why);
        double area = 2e-3 * 2e-3, bore = 16 * Math.PI * 100e-6 * 100e-6, barrel = 16 * Math.PI * (150e-6 * 150e-6 - 100e-6 * 100e-6);
        // the 32-gon a round via is drawn as, against the circle: well inside 1 % of each fraction
        foreach (var (layer, _, _) in low!.Mixture.Layers)
        {
            output.WriteLine($"{layer.Name}: copper {layer.CopperFraction:P3}, dielectric {layer.DielectricFraction:P3}, void {layer.VoidFraction:P3}");
            bool plane = layer.DielectricFraction == 0;
            Assert.Equal(bore / area, layer.VoidFraction, 0.01 * bore / area);
            Assert.Equal(plane ? 1 - bore / area : barrel / area, layer.CopperFraction, 0.01 * barrel / area);
        }
        Assert.Equal(16, low.Vias);
    }

    /// <summary>
    /// Blocks tiling a board: a plane or a laminate running under both is replaced by the two together, though neither holds it.
    /// Left in the run it was cut to nothing by the blocks it lay under, and its empty remains failed the mesh after the whole
    /// geometry had been built.
    /// </summary>
    [Fact]
    public void TwoBlocksTilingTheBoard_ReplaceWhatRunsUnderBoth()
    {
        string ws = Workspace();
        WriteBoard(ws);
        var (doc, e, _) = BoardDocument(ws);
        long z0 = Z(e, 0), dz = Z(e, 1) - z0;
        C3dEffectiveBlock[] halves =
        [
            new() { Name = "west", Min = new(0, 0, z0), Size = new(1500 * Um, 3000 * Um, dz), Enabled = true },
            new() { Name = "east", Min = new(1500 * Um, 0, z0), Size = new(1500 * Um, 3000 * Um, dz), Enabled = true },
        ];
        var together = ThermalEffectiveBlocks.CoveredTogether(doc, e, halves);
        var spanning = e.Solids.Where(s => ThermalEffectiveBlocks.Replaceable(e, s) && Em3dProblem.Bounds(s.Primitive) is var bb
                                           && bb.X0 < 1.5e-3 && bb.X1 > 1.5e-3).Select(s => s.Name).ToList();
        Assert.NotEmpty(spanning);
        Assert.Equal(spanning.Order(StringComparer.Ordinal), together.Order(StringComparer.Ordinal));
        // and one block alone replaces nothing together
        Assert.Empty(ThermalEffectiveBlocks.CoveredTogether(doc, e, [halves[0]]));
        // drawn by hand to the board's edge, short of it by under a micrometre (the field's board was 78 nm wider than its
        // blocks): still replaced, rather than left in the run as an edge strip the mesher must fill
        halves[0].Min = new(500, 0, z0);
        halves[0].Size = new(1500 * Um - 500, 3000 * Um, dz);
        Assert.Equal(spanning.Order(StringComparer.Ordinal), ThermalEffectiveBlocks.CoveredTogether(doc, e, halves).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// A pour shaped like an L under two blocks that cover the L but not the box round it: judged on its box it was kept and cut
    /// to nothing, and the run refused after meshing ("selected nothing in the mesh"). Judged on its outline it is replaced.
    /// The laminate, which does reach past the blocks, is still kept.
    /// </summary>
    [Fact]
    public void AnLShapedPourUnderTwoBlocks_IsReplacedThoughItsBoxReachesPastThem()
    {
        string ws = Workspace();
        WriteBoard(ws, """{"$type": "Poly", "Layer": {"Layer": 2, "Datatype": 0}, "Xy": [0, 0, 3000000, 0, 3000000, 1500000, 1500000, 1500000, 1500000, 3000000, 0, 3000000]}""");
        var (doc, e, _) = BoardDocument(ws);
        long z0 = Z(e, 0), dz = Z(e, 1) - z0;
        C3dEffectiveBlock[] blocks =
        [
            new() { Name = "south", Min = new(0, 0, z0), Size = new(3000 * Um, 1500 * Um, dz), Enabled = true },
            new() { Name = "northwest", Min = new(0, 1500 * Um, z0), Size = new(1500 * Um, 1500 * Um, dz), Enabled = true },
        ];
        var pour = e.Solids.Single(s => s.Role == Em3dRole.Conductor && s.Primitive is Em3dExtrudedPolygon { Outline.Count: 6 });
        var together = ThermalEffectiveBlocks.CoveredTogether(doc, e, blocks);
        Assert.Contains(pour.Name, together);
        Assert.DoesNotContain(together, n => e.Origins[n].Kind == Em3dObjectKind.Dielectric);
    }

    /// <summary>
    /// Close Gaps: blocks drawn by hand stop tens of micrometres short of each other and of the board's edge, and everything
    /// crossing a strip stays in the run, cut by every block. Closed, the blocks cover the whole board; a side further than
    /// <see cref="ThermalEffectiveBlocks.GapReach"/> from anything is left as drawn.
    /// </summary>
    [Fact]
    public void CloseGaps_MeetsTheNeighbourAndTheBoardsEdge_WithinReachOnly()
    {
        string ws = Workspace();
        WriteBoard(ws);
        var (doc, e, _) = BoardDocument(ws);
        long z0 = Z(e, 0), dz = Z(e, 1) - z0;
        doc.EffectiveBlocks =
        [
            new() { Name = "west", Min = new(0, 0, z0), Size = new(1470 * Um, 2980 * Um, dz), Enabled = true },
            new() { Name = "east", Min = new(1500 * Um, 0, z0), Size = new(1500 * Um, 3000 * Um, dz), Enabled = true },
        ];
        static HashSet<string> Replaced(C3dDocument d, C3dElaboration el)
        {
            var set = new HashSet<string>(ThermalEffectiveBlocks.CoveredTogether(d, el, d.EffectiveBlocks), StringComparer.Ordinal);
            foreach (var b in d.EffectiveBlocks) set.UnionWith(ThermalEffectiveBlocks.Lower(d, el, b, el.Technology!, 1, out _)!.Removed);
            return set;
        }
        Assert.True(ThermalEffectiveBlocks.Coverage(doc, e, Replaced(doc, e))!.Value.Covered < 1);

        var moves = ThermalEffectiveBlocks.ClosedGaps(doc, e);
        var west = Assert.Single(moves);
        Assert.Equal(("west", new C3dPoint3(0, 0, z0), new C3dPoint3(1500 * Um, 3000 * Um, dz)), (west.Name, west.Min, west.Size));
        doc.EffectiveBlocks[0].Min = west.Min;
        doc.EffectiveBlocks[0].Size = west.Size;
        var after = Replaced(doc, e);
        Assert.Equal(1, ThermalEffectiveBlocks.Coverage(doc, e, after)!.Value.Covered, 9);
        var barrels = e.Solids.Where(s => s.Role != Em3dRole.Air && e.Origins[s.Name].Kind == Em3dObjectKind.Via).Select(s => s.Name).ToList();
        Assert.NotEmpty(barrels);
        Assert.All(barrels, b => Assert.Contains(b, after));

        // 1.2 mm apart: drawn so on purpose, left alone
        doc.EffectiveBlocks[0].Size = new(900 * Um, 3000 * Um, dz);
        doc.EffectiveBlocks[1].Min = new(2100 * Um, 0, z0);
        doc.EffectiveBlocks[1].Size = new(900 * Um, 3000 * Um, dz);
        Assert.Empty(ThermalEffectiveBlocks.ClosedGaps(doc, e));

        // the editor's Close Gaps Between Blocks: the same sides, one undo entry
        doc.EffectiveBlocks[0].Size = new(1470 * Um, 2980 * Um, dz);
        doc.EffectiveBlocks[1].Min = new(1500 * Um, 0, z0);
        doc.EffectiveBlocks[1].Size = new(1500 * Um, 3000 * Um, dz);
        string path = WriteC3d(ws, doc);
        var posted = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        using var vm = new CircuitRF.Ui.ThreeD.C3dEditorViewModel(path, C3dPersistence.LoadFromFile(path), () => new PatchRecordingBackend(),
                                                                  () => Path.Combine(ws, ".cws"), posted.Enqueue);
        vm.Start();
        Assert.True(SpinWait.SpinUntil(() => { while (posted.TryDequeue(out var a)) a(); return vm.Elaboration is { Ok: true }; },
                                       TimeSpan.FromSeconds(30)), "the model never elaborated");
        Assert.Null(vm.CloseEffectiveBlockGaps());
        Assert.Equal((west.Min, west.Size), (vm.Document.EffectiveBlocks[0].Min, vm.Document.EffectiveBlocks[0].Size));
        vm.UndoRedo.Undo();
        Assert.Equal(new C3dPoint3(1470 * Um, 2980 * Um, dz), vm.Document.EffectiveBlocks[0].Size);
    }

    /// <summary>
    /// The precedence cuts a prism can state are made as polygons before Gmsh (GmshPrismCuts): a block over most of a board cuts its
    /// planes (holed by the vias) and its laminate band by band. Solved both ways — the cuts as polygons, and every cut left to
    /// Gmsh — the same board reads the same temperature, and Gmsh is left fewer cuts.
    /// </summary>
    [GmshFact]
    public void ThePlaneCuts_SolveAsGmshsCuts()
    {
        string ws = Workspace();
        WriteBoard(ws);
        var (doc, e, _) = BoardDocument(ws);
        long z0 = Z(e, 0), z1 = Z(e, 1);
        doc.Objects = [BoxDbu("sink", "Copper", 0, 0, z0 - 300 * Um, 3000 * Um, 3000 * Um, 300 * Um)];
        doc.HeatSources = [Sheet("fet", 0, 2100, 1200, 600, 600, "1", offsetDbu: z1)];
        doc.Probes = [new C3dProbe { Name = "p", Point = new(2400 * Um, 1500 * Um, z1) }];
        doc.EffectiveBlocks = [new C3dEffectiveBlock { Name = "most", Min = new(0, 0, z0), Size = new(2000 * Um, 3000 * Um, z1 - z0), Enabled = true }];
        doc.Setups = [EmSetupPersistence.ToEmbedded(Thermal("Hot", new CemThermal
        {
            Boundaries = [Fixed("sink/zmin")], Measures = ["T = Tavg(p)"],
            Mesh = new CemThermalMesh { MinThroughThickness = 1, Order = 1 },
        }))];
        string geo = Path.Combine(ws, "results", "Cell Hot.thermal", GmshGeoWriter.GeoFile);
        // the operands Gmsh cuts with: every solid named in a BooleanDifference's tool list
        int Cuts() => File.ReadLines(geo).Where(l => l.Contains("BooleanDifference", StringComparison.Ordinal))
                                         .Sum(l => Regex.Count(l[l.IndexOf("}{", StringComparison.Ordinal)..], @"[sv]\d+\[\]"));

        double planar = Run(ws, doc, "Hot").Data!["T"].RealValues[0];
        int planarCuts = Cuts();
        GmshPrismCuts.Off.Value = true;
        double gmsh;
        try { gmsh = Run(ws, doc, "Hot").Data!["T"].RealValues[0]; }
        finally { GmshPrismCuts.Off.Value = false; }
        output.WriteLine($"T: {planar:F4} °C with the cuts as polygons ({planarCuts} cutting operands left to Gmsh), {gmsh:F4} °C with Gmsh's ({Cuts()})");
        Assert.True(planarCuts < Cuts());
        Assert.Equal(gmsh - 25, planar - 25, 0.01 * (gmsh - 25));
    }

    /// <summary>
    /// A second-order thermal mesh is curved only when a solid is genuinely curved, as an EM mesh is: on an imported board whose
    /// only curves were its via barrels, Gmsh's elastic curving took 433 s of a 529 s mesh and improved no element. A board's
    /// drilled barrels leave it straight-sided; a cylinder drawn in the view curves it.
    /// </summary>
    [Fact]
    public void ASecondOrderThermalMesh_IsCurvedOnlyByACurvedSolid_NotByTheBoardsVias()
    {
        string ws = Workspace();
        WriteBoard(ws);
        var (doc, e, _) = BoardDocument(ws);
        long z0 = Z(e, 0);
        doc.Objects = [BoxDbu("sink", "Copper", 0, 0, z0 - 300 * Um, 3000 * Um, 3000 * Um, 300 * Um)];
        e = C3dElaborator.ElaborateOnce(doc, WriteC3d(ws, doc), null);
        var t = new CemThermal { Boundaries = [Fixed("sink/zmin")], Mesh = new CemThermalMesh { Order = 2 } };
        var low = ThermalLowerings.Build(doc, e, t, 1, out string? why);
        Assert.True(low is not null, why);
        Assert.Contains(low!.Input.Solids, s => s.Primitive is Em3dCylinder);
        Assert.Contains(GmshGeoWriter.StraightSidedLine, low.Gmsh.Geo);
        Assert.DoesNotContain(GmshGeoWriter.CurvingLine, low.Gmsh.Geo);
        var pin = new Em3dSolid("pin", "Copper", Em3dRole.Conductor, new Em3dCylinder(new Point3(0, 0, -1e-3), new Point3(0, 0, -0.5e-3), 1e-4), 999);
        Assert.True(GmshGeoWriter.CurvedThermal(low.Input with { Solids = [.. low.Input.Solids, pin] }));
    }

    /// <summary>
    /// Blocks meant to tile a board with a strip left between them: everything crossing the strip stays in the run, cut by both
    /// blocks — minutes of geometry on a real board where the tiled one takes seconds. Check warns, giving the share left; tiled,
    /// it says nothing.
    /// </summary>
    [Fact]
    public void BlocksLeavingAStripOfBoard_AreWarnedOf()
    {
        string ws = Workspace();
        WriteBoard(ws);
        var (doc, e, _) = BoardDocument(ws);
        long z0 = Z(e, 0), dz = Z(e, 1) - z0;
        doc.EffectiveBlocks =
        [
            new() { Name = "west", Min = new(0, 0, z0), Size = new(1450 * Um, 3000 * Um, dz), Enabled = true },
            new() { Name = "east", Min = new(1500 * Um, 0, z0), Size = new(1500 * Um, 3000 * Um, dz), Enabled = true },
        ];
        var setup = Thermal("T", new CemThermal { Boundaries = [new CemThermalBoundary { Face = C3dThermal.ExposedFaces, Kind = ThermalBoundaryKind.Convection, H = "10", AmbientC = "25" }] });
        var gap = Assert.Single(C3dThermal.Setup("T", setup, doc, e, e.Resolution!), d => d.Id == C3dThermal.D.BlockGapsId);
        Assert.Contains("leave 1.6 % of the board (0.144 mm²) uncovered", gap.Render());   // 50 µm less the 1 µm a block may fall short each side

        doc.EffectiveBlocks[0].Size = new(1500 * Um, 3000 * Um, dz);
        Assert.DoesNotContain(C3dThermal.Setup("T", setup, doc, e, e.Resolution!), d => d.Id == C3dThermal.D.BlockGapsId);
    }

    /// <summary>
    /// A block drawn from a face part-way up the board holds none of the through vias under it whole, so it replaces none and
    /// the many-vias count does not move. Those vias are counted and their span given; Fit Height to Vias takes the block from
    /// the lowest via's bottom to the highest via's top, and then every via under it is replaced.
    /// </summary>
    [Fact]
    public void ABlockShortOfTheVias_SaysSo_AndFittingItsHeightReplacesThem()
    {
        string ws = Workspace();
        WriteBoard(ws);
        var (doc, e, _) = BoardDocument(ws);
        long z0 = Z(e, 0), z1 = Z(e, 1);
        var block = new C3dEffectiveBlock { Name = "vias", Enabled = true, Min = new(500 * Um, 500 * Um, z0 + 70 * Um), Size = new(2000 * Um, 2000 * Um, z1 - z0 - 70 * Um) };
        var low = ThermalEffectiveBlocks.Lower(doc, e, block, e.Technology!, 0, out string? why);
        Assert.True(low is not null, why);
        var partly = ThermalEffectiveBlocks.ViasReachingOut(doc, e, [block], new HashSet<string>(low!.Removed));
        Assert.Equal(16, partly.Count);
        Assert.Equal(z0 * 1e-9, partly.Z0, 1e-12);
        Assert.Equal(z1 * 1e-9, partly.Z1, 1e-12);
        Assert.Contains("Fit Height to Vias", C3dThermal.D.ManyVias("T", 120, partly.Count, partly.Z0, partly.Z1, partly.Block).Render());
        doc.EffectiveBlocks = [block];
        Assert.Equal("Vias: 16 in the model, 0 replaced by the effective block(s), 16 meshed one by one (16 of them under a block but " +
                     "running past its top or bottom). The blocks cover 44.5 % of the board.",
                     ThermalEffectiveBlocks.ViaSummary(doc, e, new HashSet<string>(low.Removed)));

        var fit = ThermalEffectiveBlocks.ViaHeight(doc, e, block, out why);
        Assert.Equal((z0, z1 - z0), fit);
        block.Min = new(block.Min.X, block.Min.Y, fit!.Value.MinZ);
        block.Size = new(block.Size.X, block.Size.Y, fit.Value.SizeZ);
        low = ThermalEffectiveBlocks.Lower(doc, e, block, e.Technology!, 0, out why);
        Assert.True(low is not null, why);
        Assert.Equal(16, low!.Removed.Count(n => e.Origins[n].Kind == Em3dObjectKind.Via && e.Solids.First(s => s.Name == n).Role != Em3dRole.Air));
        Assert.Equal(0, ThermalEffectiveBlocks.ViasReachingOut(doc, e, [block], new HashSet<string>(low.Removed)).Count);
        Assert.Equal("Vias: 16 in the model, 16 replaced by the effective block(s), 0 meshed one by one. The blocks cover 44.5 % of the board.",
                     ThermalEffectiveBlocks.ViaSummary(doc, e, new HashSet<string>(low.Removed)));

        // the editor's Fit Height to Vias: the same height, one undo entry, and the footprint kept
        block.Min = new(500 * Um, 500 * Um, z0 + 70 * Um);
        block.Size = new(2000 * Um, 2000 * Um, z1 - z0 - 70 * Um);
        doc.EffectiveBlocks = [block];
        string path = WriteC3d(ws, doc);
        var posted = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        using var vm = new CircuitRF.Ui.ThreeD.C3dEditorViewModel(path, C3dPersistence.LoadFromFile(path), () => new PatchRecordingBackend(),
                                                                  () => Path.Combine(ws, ".cws"), posted.Enqueue);
        vm.Start();
        Assert.True(SpinWait.SpinUntil(() => { while (posted.TryDequeue(out var a)) a(); return vm.Elaboration is { Ok: true }; },
                                       TimeSpan.FromSeconds(30)), "the model never elaborated");
        Assert.Contains("16 via(s) run past its top or bottom", vm.EffectiveBlockSummary(vm.Document.EffectiveBlocks[0]));
        Assert.Null(vm.FitEffectiveBlockToVias("vias"));
        var fitted = vm.Document.EffectiveBlocks[0];
        Assert.Equal((z0, z1 - z0, 500 * Um, 2000 * Um), (fitted.Min.Z, fitted.Size.Z, fitted.Min.X, fitted.Size.X));
        Assert.DoesNotContain("run past", vm.EffectiveBlockSummary(fitted));
        vm.UndoRedo.Undo();
        Assert.Equal(z0 + 70 * Um, vm.Document.EffectiveBlocks[0].Min.Z);
    }

    /// <summary>
    /// A stackup entry that names no material carries its own εr and tanδ and no thermal conductivity. Check skipped it as an
    /// undefined material, so a board straight from an import passed check and Simulate, and the run reached the solve after
    /// the whole mesh. It is refused, naming the entry and how to give it one.
    /// </summary>
    [Fact]
    public void AStackupEntryNamingNoMaterial_IsRefusedByCheck_NotFoundByTheSolve()
    {
        string ws = Workspace();
        WriteBoard(ws);
        string techPath = Path.Combine(ws, "board.ctech");
        var tech = TechPersistence.LoadFromFile(techPath);
        foreach (var l in tech.Stackup!.Layers.Where(l => l.Kind == StackupKind.Dielectric)) { l.Material = null; l.Epsr = 4.4; }
        TechPersistence.SaveToFile(techPath, tech);
        var (doc, e, path) = BoardDocument(ws);
        var setup = Thermal("Hot", new CemThermal { Boundaries = [new() { Face = C3dThermal.ExposedFaces, Kind = ThermalBoundaryKind.Convection, H = "10", AmbientC = "25" }] });
        doc.HeatSources = [Sheet("fet", 0, 1250, 1250, 500, 500, "1", offsetDbu: Z(e, 1))];
        var found = C3dThermal.Setup("Hot", setup, doc, e, C3dResolver.Resolve(doc, C3dCell.Of(path)));
        var stackup = found.Where(d => d.Id == C3dThermal.D.MaterialKId).Select(d => d.Render()).ToList();
        Assert.NotEmpty(stackup);
        Assert.All(stackup, m => Assert.Contains("names no material", m));
    }

    /// <summary>
    /// The size estimate before meshing: a solid a block reaches into is meshed only outside it, so its box is not counted where
    /// the block is (a board's laminate cut to an edge strip read 11 million tetrahedra, against a real mesh of 67,000). And a
    /// solve larger than the machine's memory is said, with what makes it smaller.
    /// </summary>
    [Fact]
    public void TheSizeEstimate_LeavesOutWhatABlockCovers_AndSaysWhenItWillNotFit()
    {
        // through-thickness sizing, so the laminate's own count is the large one being left out (flat layers would hide it)
        var sizing = ThermalLowerings.Sizing(new CemThermalMesh { ThinLayerAspect = 1 });
        // a 100 µm laminate over 1 cm², and a 1 mm block over 99 % of it (a block stands for the board's whole thickness)
        Em3dSolid Slab(string name, string material, double x1, double z1) => new(name, material, Em3dRole.Dielectric,
            new Em3dBox(new Point3(0, 0, 0), new Point3(x1, 0.01, z1)), 1);
        var alone = new GmshThermalInput([Slab("laminate", "FR-4", 0.01, 1e-4)], [], [], Exposed: false, [], sizing);
        var underBlock = new GmshThermalInput([Slab("laminate", "FR-4", 0.01, 1e-4), Slab("b", ThermalEffectiveBlocks.EffectiveMaterial("b"), 0.0099, 1e-3)],
                                              [], [], Exposed: false, [], sizing);
        long a = ThermalSizeEstimate.Of(alone).Elements, b = ThermalSizeEstimate.Of(underBlock).Elements;
        Assert.True(b < a / 10, $"a laminate under a block for 99 % of it still counts {b:N0} of its {a:N0} elements");

        var big = ThermalSizeEstimate.Of(1_000_000_000, 400_000_000, new CircuitRF.Thermal.ThermalSolveOptions());
        Assert.Contains("more than this machine's 16 GB", big.MemoryWarning(16L << 30));
        Assert.Null(ThermalSizeEstimate.Of(1000, 200, new CircuitRF.Thermal.ThermalSolveOptions()).MemoryWarning(16L << 30));
    }

    /// <summary>
    /// A thin, wide layer's elements may be ThinLayerAspect times wider than deep (4 by default, measured: RESOLVED). Only a
    /// LAYER, 20 times wider than thick: a die or a flange keeps its through-thickness sizing, where flattening it lost 3–5 %
    /// of Rth_jc on Die to Heatsink. Aspect 1 is the sizing every solid had before. The key round-trips through the setup and a
    /// value below 1 is refused by check.
    /// </summary>
    [Fact]
    public void AThinLayer_IsSizedFlat_ADieIsNot_AndAspectOneIsTheOldSizing()
    {
        Em3dSolid Slab(string name, double w, double t) => new(name, "FR-4", Em3dRole.Dielectric, new Em3dBox(new Point3(0, 0, 0), new Point3(w, w, t)), 1);
        var layer = Slab("laminate", 0.02, 1e-4);           // 200 times wider than thick
        var die = Slab("die", 1e-3, 1e-4);                   // 10 times
        var big = Slab("room", 0.2, 0.2);                    // sets the largest element well above both
        double Size(Em3dSolid s, double aspect)
            => GmshGeoWriter.ThermalSolidSizeM(new GmshThermalInput([layer, die, big], [], [], Exposed: false, [],
                   ThermalLowerings.Sizing(new CemThermalMesh { ThinLayerAspect = aspect })), s);
        Assert.Equal(ThermalLowerings.DefaultThinLayerAspect, ThermalLowerings.Sizing(null).ThinLayerAspect);
        Assert.Equal(0.5e-4, Size(layer, 1), 1e-12);         // two elements through it
        Assert.Equal(4 * 0.5e-4, Size(layer, 4), 1e-12);     // four times wider than deep
        Assert.Equal(0.5e-4, Size(die, 4), 1e-12);           // not a layer
        Assert.Equal(0.5e-4, Size(die, 1), 1e-12);

        var setup = Thermal("T", new CemThermal { Boundaries = [Fixed("x/zmin")], Mesh = new CemThermalMesh { ThinLayerAspect = 6 } });
        var back = EmSetupPersistence.Deserialize(EmSetupPersistence.Serialize(setup));
        Assert.Equal(6, back.Thermal!.Mesh!.ThinLayerAspect);
        setup.Thermal!.Mesh!.ThinLayerAspect = 0.5;
        var found = C3dThermal.Setup("T", setup, new C3dDocument(), null, C3dResolver.Resolve(new C3dDocument(), C3dCell.None));
        Assert.Contains(found, d => d.Render().Contains("Mesh.ThinLayerAspect 0.5", StringComparison.Ordinal));
    }

    private static (C3dDocument Doc, C3dElaboration E, string Path) BoardDocument(string ws)
    {
        var doc = new C3dDocument { Instances = [new C3dInstance { Name = "U1", CellRef = "../../Board", View = C3dInstanceView.Layout }] };
        string path = WriteC3d(ws, doc);
        var e = C3dElaborator.ElaborateOnce(doc, path, null);
        Assert.True(e.Ok, string.Join(" ", e.Refusals));
        return (doc, e, path);
    }

    /// <summary>
    /// A heat sheet on the board's top where the top copper is etched away lies on the top of an enabled block's box and on no
    /// solid of the layout but the via pads: the block is what the run meshes there, so it holds the sheet. Disabled, most of the
    /// sheet floats over the laminate, and check says so.
    /// </summary>
    [Fact]
    public void ASheetOnAnEnabledBlocksTop_LiesOnTheBlock()
    {
        string ws = Workspace();
        WriteBoard(ws);
        string clay = Path.Combine(ws, "Board", "layout", "Board.clay");
        const string topCopper = "\"Layer\": {\"Layer\": 1, \"Datatype\": 0}, \"X1\": 0, \"Y1\": 0, \"X2\": 3000000";
        File.WriteAllText(clay, File.ReadAllText(clay).Replace(topCopper, topCopper[..^7] + "1000000"));   // top copper: x 0..1 mm
        var (doc, e, path) = BoardDocument(ws);
        doc.EffectiveBlocks = [new C3dEffectiveBlock { Name = "vias", Min = new(500 * Um, 500 * Um, Z(e, 0)), Size = new(2000 * Um, 2000 * Um, Z(e, 1) - Z(e, 0)), Enabled = true }];
        doc.HeatSources = [Sheet("fet", 0, 1200, 1200, 600, 600, "1", offsetDbu: Z(e, 1))];
        Assert.Empty(C3dThermal.Places(doc, e));

        doc.EffectiveBlocks[0].Enabled = false;
        var hit = Assert.Single(C3dThermal.Places(doc, e));
        Assert.Equal((C3dThermal.D.SourceOutsideId, CircuitRF.Diagnostics.DiagnosticSeverity.Warning), (hit.Id, hit.Severity));
    }

    /// <summary>The board's bottom (0) or top (1) height, DBU.</summary>
    private static long Z(C3dElaboration e, int top)
        => (long)Math.Round((top == 0 ? e.Solids.Min(s => Em3dProblem.Bounds(s.Primitive).Z0) : e.Solids.Max(s => Em3dProblem.Bounds(s.Primitive).Z1)) * 1e9);

    /// <summary>
    /// The thermal series review: a block that cuts into a board solid only in part takes its footprint out of that solid's
    /// faces, so a condition on the board's bottom face must take in the block's bottom too — or the sink under the via field,
    /// exactly where the heat leaves, is silently insulated. The lowering names the block beside the face; the .geo's own[]
    /// reads both volumes.
    /// </summary>
    [Fact]
    public void AFaceTheBlockCutsInto_TakesInTheBlocksFootprint()
    {
        string ws = Workspace();
        WriteBoard(ws);
        var doc = new C3dDocument { Instances = [new C3dInstance { Name = "U1", CellRef = "../../Board", View = C3dInstanceView.Layout }] };
        string path = WriteC3d(ws, doc);
        var e0 = C3dElaborator.ElaborateOnce(doc, path, null);
        Assert.True(e0.Ok, string.Join(" ", e0.Refusals));
        long z0 = (long)Math.Round(e0.Solids.Min(s => Em3dProblem.Bounds(s.Primitive).Z0) * 1e9);
        long z1 = (long)Math.Round(e0.Solids.Max(s => Em3dProblem.Bounds(s.Primitive).Z1) * 1e9);
        var bottom = e0.Solids.Where(s => s.Role != Em3dRole.Air).MinBy(s => Em3dProblem.Bounds(s.Primitive).Z0)!;
        string face = bottom.Name + (e0.Provenance[bottom.Name].FaceNames.Contains("zmin") ? "/zmin" : "/bottom");
        doc.EffectiveBlocks = [new C3dEffectiveBlock { Name = "vias", Enabled = true, Min = new(500 * Um, 500 * Um, z0), Size = new(2000 * Um, 2000 * Um, z1 - z0) }];
        var t = new CemThermal { Boundaries = [Fixed(face)] };
        path = WriteC3d(ws, doc);
        var e = C3dElaborator.ElaborateOnce(doc, path, null);
        var low = ThermalLowerings.Build(doc, e, t, 1, out string? why);
        Assert.True(low is not null, why);
        var f = low!.Input.Faces.Single(x => x.Name == face);
        int block = low.Input.Solids.ToList().FindIndex(x => x.Name == "vias");
        Assert.Equal([block], f.AlsoSolids);
        Assert.Contains($"Volume{{s{f.Solid}[], s{block}[]}}", low.Gmsh.Geo);
        Assert.Contains(low.Notes, n => n.Contains($"The face '{face}' takes in the footprint of effective block(s) 'vias'"));
    }

    // ── gate 5: a submodel of S5 ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// brief 72's S5 quarter model solved whole (coarse) and as a submodel round the source (fine), its cut faces fixed to the
    /// whole solution: the submodel's peak meets the Fourier series to brief 72's 0.1 %. A region shrunk until it cuts the
    /// source's neighbourhood carries the flux-mismatch warning; the region well clear of it does not.
    /// </summary>
    [GmshFact]
    [Trait("Category", "Benchmark")]     // ~10 s: the whole model and two submodels, meshed and solved
    public void Gate5_S5AsASubmodel_MeetsTheReference_AndATooSmallRegionIsSaid()
    {
        string ws = Workspace();
        var reference = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(PalaceBackendTests.RepoRoot(), "testdata", "thermal",
                                                           "spreading", "spreading.json"))).RootElement.GetProperty("reference");
        double centre = reference.GetProperty("T_centre_degC").GetDouble();
        // the whole model deliberately coarse at the source (its smaller side in ONE element): the submodel is what resolves it
        var whole = Thermal("Whole", new CemThermal
        {
            Boundaries = [Fixed("layer2/zmin")], Measures = ["Tc = T(c)"], Mesh = new CemThermalMesh { SizeFromSources = 1 },
        });
        var sub = Thermal("Sub", new CemThermal
        {
            Submodel = new CemThermalSubmodel { From = "Whole", Region = "fine" },
            Measures = ["Tc = T(c)"],
            Mesh = new CemThermalMesh { SizeFromSources = 10 },
        });
        var tight = Thermal("Tight", new CemThermal
        {
            Submodel = new CemThermalSubmodel { From = "Whole", Region = "tight" },
            Measures = ["Tc = T(c)"],
            Mesh = new CemThermalMesh { SizeFromSources = 10 },
        });
        var doc = new C3dDocument
        {
            Objects = [Box("layer1", "Si", 1000, 1000, -100, 1000, 1000, 100), Box("layer2", "Cu", 1000, 1000, -1100, 1000, 1000, 1000)],
            HeatSources = [Sheet("src", 0, 1000, 1000, 100, 50, "0.25")],
            Probes = [new C3dProbe { Name = "c", Point = new(1000 * Um, 1000 * Um, 0) }],
            MeshRegions =
            [
                new C3dMeshRegion { Name = "fine", Min = new(1000 * Um, 1000 * Um, -400 * Um), Size = new(500 * Um, 500 * Um, 400 * Um), SizeUm = 25 },
                new C3dMeshRegion { Name = "tight", Min = new(1000 * Um, 1000 * Um, -30 * Um), Size = new(130 * Um, 80 * Um, 30 * Um), SizeUm = 10 },
            ],
            Setups = [EmSetupPersistence.ToEmbedded(whole), EmSetupPersistence.ToEmbedded(sub), EmSetupPersistence.ToEmbedded(tight)],
        };
        string path = WriteC3d(ws, doc);
        var fine = RunFile(ws, path, "Sub");
        var small = RunFile(ws, path, "Tight");
        double wholeTc = C3dSetupsResult(ws, "Whole")["Tc"].RealValues[0];
        double subTc = fine.Data!["Tc"].RealValues[0], tightTc = small.Data!["Tc"].RealValues[0];
        double rise = centre - 25;
        foreach (var (r, label) in new[] { (fine, "fine"), (small, "tight") })
        {
            output.WriteLine($"── {label}");
            foreach (string n in (r.Notes ?? []).Where(n => n.Contains("Submodel") || n.Contains("Cut faces") || n.Contains("mesh:"))) output.WriteLine(n);
            foreach (string w in r.Warnings) output.WriteLine("warning: " + w);
        }
        output.WriteLine($"centre: series {centre:F5}; whole {wholeTc:F5} ({100 * (wholeTc - centre) / rise:+0.000;-0.000} %); " +
                         $"submodel {subTc:F5} ({100 * (subTc - centre) / rise:+0.000;-0.000} %); tight {tightTc:F5}");
        Assert.True(Math.Abs(subTc - centre) <= 1e-3 * rise, $"submodel centre {subTc}");
        Assert.Contains(fine.Notes!, n => n.Contains("was solved first: it had no result"));
        Assert.Contains(small.Notes!, n => n.Contains("was solved from the model as it is now, so it was reused"));
        double fineMismatch = fine.Data!["thermal.Submodel:mismatch"].RealValues[0], tightMismatch = small.Data!["thermal.Submodel:mismatch"].RealValues[0];
        output.WriteLine($"pointwise mismatch: fine {100 * fineMismatch:F2} %, tight {100 * tightMismatch:F2} %");
        Assert.DoesNotContain(fine.Warnings, w => w.Contains("Enlarge the region"));
        Assert.Contains(small.Warnings, w => w.Contains("Enlarge the region"));
    }

    /// <summary>A region wholly inside one solid, its top on that solid's: the solid cut to the box is the box, and was deleted with it.</summary>
    [GmshFact]
    public void ASubmodelInsideOneSolid_IsMeshed()
    {
        string ws = Workspace();
        var whole = Thermal("Whole", new CemThermal { Boundaries = [Fixed("layer1/zmin")] });
        var sub = Thermal("Sub", new CemThermal { Submodel = new CemThermalSubmodel { From = "Whole", Region = "near" } });
        string path = WriteC3d(ws, new C3dDocument
        {
            Objects = [Box("layer1", "Cu", 0, 0, -200, 1000, 1000, 200)],
            HeatSources = [Sheet("src", 0, 450, 450, 100, 100, "1")],
            MeshRegions = [new C3dMeshRegion { Name = "near", Min = new(300 * Um, 300 * Um, -150 * Um), Size = new(400 * Um, 400 * Um, 150 * Um), SizeUm = 50 }],
            Setups = [EmSetupPersistence.ToEmbedded(whole), EmSetupPersistence.ToEmbedded(sub)],
        });
        var r = RunFile(ws, path, "Sub");
        Assert.True(r.Status == EmRunStatus.Ok, r.Error);
    }

    /// <summary>
    /// brief-em3d-87 R-em3d87-4 — a submodel reuses its From setup's stored solution only while that solution's inputs are
    /// the model's: after an edit to a file the whole model was solved from (here Cu's k in the technology), the From setup is
    /// solved first, a note names the file, and the submodel's answer moves with it.
    /// </summary>
    [GmshFact]
    public void R87_ASubmodel_SolvesItsFromSetupAgain_WhenAFileTheWholeModelReadHasChanged()
    {
        string ws = Workspace();
        var whole = Thermal("Whole", new CemThermal { Boundaries = [Fixed("layer2/zmin")], Measures = ["Tc = T(c)"], Mesh = new CemThermalMesh { SizeFromSources = 1 } });
        var sub = Thermal("Sub", new CemThermal
        {
            Submodel = new CemThermalSubmodel { From = "Whole", Region = "fine" }, Measures = ["Tc = T(c)"],
            Mesh = new CemThermalMesh { SizeFromSources = 1 },
        });
        string path = WriteC3d(ws, new C3dDocument
        {
            Objects = [Box("layer1", "Si", 1000, 1000, -100, 1000, 1000, 100), Box("layer2", "Cu", 1000, 1000, -1100, 1000, 1000, 1000)],
            HeatSources = [Sheet("src", 0, 1000, 1000, 100, 50, "0.25")],
            Probes = [new C3dProbe { Name = "c", Point = new(1000 * Um, 1000 * Um, 0) }],
            MeshRegions = [new C3dMeshRegion { Name = "fine", Min = new(1000 * Um, 1000 * Um, -400 * Um), Size = new(500 * Um, 500 * Um, 400 * Um), SizeUm = 100 }],
            Setups = [EmSetupPersistence.ToEmbedded(whole), EmSetupPersistence.ToEmbedded(sub)],
        });
        var first = RunFile(ws, path, "Sub");
        var again = RunFile(ws, path, "Sub");
        string techPath = Path.Combine(ws, "tech.ctech");
        var tech = TechPersistence.LoadFromFile(techPath);
        tech.Materials!.Single(m => m.Name == "Cu").ThermalK = 100;
        TechPersistence.SaveToFile(techPath, tech);
        var edited = RunFile(ws, path, "Sub");

        Assert.Contains(first.Notes!, n => n.Contains("was solved first: it had no result"));
        Assert.Contains(again.Notes!, n => n.Contains("was solved from the model as it is now, so it was reused"));
        Assert.Contains(edited.Notes!, n => n.Contains("'Whole' was solved first: 'tech.ctech' has changed since its result."));
        Assert.True(edited.Data!["Tc"].RealValues[0] > again.Data!["Tc"].RealValues[0] + 1e-3, "a poorer spreader under the source runs hotter");
    }

    // ── gate 6: symmetry ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>A centred source on a block, convection on every exposed face: modelled whole at 1 W and as the x ≥ 1 mm half
    /// at 0.5 W with a symmetry plane — the same peak, and the same whole-device Rth through SymmetryFactor. A condition on
    /// the symmetry face is refused, naming the plane.</summary>
    [GmshFact]
    public void Gate6_Symmetry_TheHalfMatchesTheWhole_AndAConditionOnThePlaneIsRefused()
    {
        string ws = Workspace();
        CemThermal T() => new()
        {
            Boundaries = [Fixed("blk/zmin"), new CemThermalBoundary { Face = C3dThermal.ExposedFaces, Kind = ThermalBoundaryKind.Convection, H = "20000", AmbientC = "25" }],
            Measures = ["Rth = (T(pk) - 25) / (P * SymmetryFactor)"],
            Mesh = new CemThermalMesh { SizeFromSources = 6 },
        };
        var wholeDoc = new C3dDocument
        {
            Objects = [Box("blk", "Si", 0, 0, 0, 2000, 2000, 500)],
            Variables = [new C3dVariable { Name = "P", Expression = "1" }],
            HeatSources = [Sheet("src", 500, 800, 900, 400, 200, "P")],
            Probes = [new C3dProbe { Name = "pk", Point = new(1000 * Um, 1000 * Um, 500 * Um) }],
            Setups = [EmSetupPersistence.ToEmbedded(Thermal("Hot", T()))],
        };
        var halfDoc = new C3dDocument
        {
            Objects = [Box("blk", "Si", 1000, 0, 0, 1000, 2000, 500)],
            Variables = [new C3dVariable { Name = "P", Expression = "0.5" }],
            HeatSources = [Sheet("src", 500, 1000, 900, 200, 200, "P")],
            Probes = [new C3dProbe { Name = "pk", Point = new(1000 * Um, 1000 * Um, 500 * Um) }],
            SymmetryPlanes = [new C3dSymmetryPlane { Axis = C3dAxis.X, At = 1000 * Um }],
            Setups = [EmSetupPersistence.ToEmbedded(Thermal("Hot", T()))],
        };
        var w = Run(ws, wholeDoc, "Hot", "Whole");
        var h = Run(ws, halfDoc, "Hot", "Half");
        double rw = w.Data!["Rth"].RealValues[0], rh = h.Data!["Rth"].RealValues[0];
        output.WriteLine($"Rth whole {rw:F5} °C/W, half {rh:F5} °C/W ({100 * (rh - rw) / rw:+0.000;-0.000} %)");
        Assert.Contains(h.Notes!, n => n.Contains("the modelled part is 1/2 of the device"));
        Assert.True(Math.Abs(rh - rw) <= 5e-3 * rw, $"half {rh} vs whole {rw}");

        var bad = T();
        bad.Boundaries!.Add(new CemThermalBoundary { Face = "blk/xmin", Kind = ThermalBoundaryKind.FixedT, TempC = "25" });
        halfDoc.Setups = [EmSetupPersistence.ToEmbedded(Thermal("Hot", bad))];
        var refused = Run(ws, halfDoc, "Hot", "Half");
        Assert.Equal(EmRunStatus.Refused, refused.Status);
        Assert.Contains("lies on the symmetry plane X", refused.Error);
    }

    // ── fixtures ─────────────────────────────────────────────────────────────────────────────────────────

    private static EmSetup Thermal(string name, CemThermal t) => new() { Name = name, Problem3D = Em3dProblemType.Thermal, Thermal = t };

    private static CemThermalBoundary Fixed(string face) => new() { Face = face, Kind = ThermalBoundaryKind.FixedT, TempC = "25" };

    private static C3dHeatSource Sheet(string name, long zUm, long u, long v, long du, long dv, string power, long? offsetDbu = null) => new()
    {
        Name = name, Power = power,
        Sheet = new C3dHeatSheet
        {
            Plane = C3dPlane.XY, Offset = offsetDbu ?? zUm * Um,
            Rect = new C3dRect { Min = new C3dPoint2(u * Um, v * Um), Size = new C3dPoint2(du * Um, dv * Um) },
        },
    };

    private static C3dBox Box(string name, string material, long x, long y, long z, long dx, long dy, long dz)
        => BoxDbu(name, material, x * Um, y * Um, z * Um, dx * Um, dy * Um, dz * Um);

    private static C3dBox BoxDbu(string name, string material, long x, long y, long z, long dx, long dy, long dz)
        => new() { Name = name, Material = material, Min = new C3dPoint3(x, y, z), Size = new C3dPoint3(dx, dy, dz) };

    private EmRunResult Run(string ws, C3dDocument doc, string setup, string cell = "Cell") => RunFile(ws, WriteC3d(ws, doc, cell), setup);

    private static EmRunResult RunFile(string ws, string path, string setup)
    {
        var loaded = C3dPersistence.LoadFromFile(path);
        var run = EmRunService.RunThreeDView(C3dSetups.ForRun(C3dSetups.Select(loaded, setup).Setup!, path), loaded, path, null, Path.Combine(ws, "results"));
        if (run.Status != EmRunStatus.Refused) Assert.True(run.Status == EmRunStatus.Ok, run.Error);
        return run;
    }

    private static DataSet C3dSetupsResult(string ws, string setup)
        => RfCore.Export.DataSetImporter.Import(Path.Combine(ws, "results", $"Cell {setup}.thermal.npy")).DataSet;

    private string Workspace(IReadOnlyList<TechThermalInterface>? interfaces = null)
    {
        string ws = Path.Combine(_root, "ws" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(ws);
        TechPersistence.SaveToFile(Path.Combine(ws, "tech.ctech"), new Technology
        {
            Name = "tech",
            Materials =
            [
                new TechMaterial { Name = "Copper", Sigma20 = 5.8e7, ThermalK = 390 },
                new TechMaterial { Name = "Cu", Sigma20 = 5.8e7, ThermalK = 390 },
                new TechMaterial { Name = "Si", Epsr = 11.9, ThermalK = 150 },
                new TechMaterial { Name = "Die", Epsr = 12.9, ThermalK = 150 },
            ],
            ThermalInterfaces = interfaces is null ? null : [.. interfaces],
        });
        WorkspacePersistence.SaveToFile(Path.Combine(ws, ".cws"), new CwsFile { DefaultTechRef = "tech.ctech" });
        return ws;
    }

    /// <summary>A 3 mm board: top, inner and bottom copper planes (70 µm) over the whole board, two 200 µm laminate layers,
    /// and a 4 × 4 field of plated vias (300 µm drill, 50 µm wall) at a 500 µm pitch under the middle.</summary>
    private static void WriteBoard(string ws, string? layer2 = null)
    {
        var tech = TechPersistence.LoadFromFile(Path.Combine(PalaceBackendTests.RepoRoot(), "examples", "3D EM", "tech", "via-transition.ctech"));
        tech.Name = "board";
        foreach (var m in tech.Materials ?? [])
            m.ThermalK = m.Name == "Copper" ? 390 : 0.3;
        foreach (var l in tech.Stackup!.Layers.Where(l => l.Kind == StackupKind.Conductor)) l.ThicknessDbu = 70 * Um;
        var via = tech.Stackup!.Layers.Single(l => l.Kind == StackupKind.Via);
        via.Fill = ViaFillKind.Plated;
        via.WallThicknessDbu = 50 * Um;
        TechPersistence.SaveToFile(Path.Combine(ws, "board.ctech"), tech);
        string Rect(int layer) => $$"""{"$type": "Rect", "Layer": {"Layer": {{layer}}, "Datatype": 0}, "X1": 0, "Y1": 0, "X2": 3000000, "Y2": 3000000}""";
        var vias = new List<string>();
        for (int i = 0; i < 4; i++)
            for (int j = 0; j < 4; j++)
                vias.Add($$"""{"$type": "Via", "Layer": {"Layer": 9, "Datatype": 0}, "X": {{(750 + 500 * i) * Um}}, "Y": {{(750 + 500 * j) * Um}}, "PadSize": 400000, "DrillSize": 300000}""");
        string clay = $$"""
            {"FormatVersion": 1, "DbuPerMicron": 1000, "DisplayUnit": "Um", "SnapDbu": 1000, "AngleMode": "AnyAngle",
             "TechRef": "../../board.ctech",
             "Shapes": [{{Rect(1)}}, {{layer2 ?? Rect(2)}}, {{Rect(4)}}, {{string.Join(", ", vias)}}], "Instances": []}
            """;
        string dir = Path.Combine(ws, "Board", "layout");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Board.clay"), clay);
    }

    private static string WriteC3d(string ws, C3dDocument doc, string cell = "Cell")
    {
        string dir = Path.Combine(ws, cell, "3d");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, cell + ".c3d");
        C3dPersistence.SaveToFile(path, doc);
        return path;
    }
}
