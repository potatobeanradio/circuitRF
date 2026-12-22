// A process whose capacitor's top-plate metal is also its bridge metal: two metals and one via between them, the upper
// metal lifted into an air bridge wherever a lift layer is drawn (StackupLayer.BridgeWithLayer). On invented data, one test
// per claim.

using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Drc;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Engine.Em3d;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Core.Design;
using CircuitRF.Engine.Mom;

namespace CircuitRF.Ui.Tests.ProcessKits;

public sealed class TwoMetalCapacitorProcessTests
{
    private static readonly LayerKey M1 = new(1, 0), M2 = new(2, 0), Post = new(3, 0), Lift = new(5, 0);
    private const string Cap = "not_interacting(not(and(2/0, 1/0), 5/0), 3/0)";     // the upper metal on the lower, off the lift, no post
    private static long Um(double v) => (long)Math.Round(v * LayoutUnits.DefaultDbuPerMicron);

    private static Technology Process()
    {
        var tech = new Technology
        {
            Name = "Two-metal process",
            Layers =
            [
                new LayerDef { Key = M1, Name = "Metal1" }, new LayerDef { Key = M2, Name = "Metal2" },
                new LayerDef { Key = Post, Name = "Post" }, new LayerDef { Key = Lift, Name = "Lift" },
            ],
        };
        tech.Stackup.Layers =
        [
            new() { Kind = StackupKind.Conductor, Name = "Metal2", ThicknessDbu = Um(2), SigmaSm = 4e7, DrawingLayers = [M2],
                    BridgeWithLayer = "Lift", BridgeHeightDbu = Um(1.5) },
            new() { Kind = StackupKind.Dielectric, Name = "Nitride", ThicknessDbu = Um(0.2), Epsr = 7, PresentWithLayer = "Metal2" },
            new() { Kind = StackupKind.Conductor, Name = "Metal1", ThicknessDbu = Um(1.5), SigmaSm = 4e7, DrawingLayers = [M1],
                    SheetAt = ConductorSheetSurface.Top },
            new() { Kind = StackupKind.Dielectric, Name = "GaAs", ThicknessDbu = Um(75), Epsr = 12.9 },
            new() { Kind = StackupKind.Conductor, Name = "Ground", ThicknessDbu = Um(4), SigmaSm = 4e7, IsGroundReference = true },
            new() { Kind = StackupKind.Via, Name = "Post", DrawingLayers = [Post], SpanFromLayer = "Metal1", SpanToLayer = "Metal2" },
        ];
        DrcRule R(string name, DrcRuleKind kind, LayerKey layer, double um, string? a = null, string? b = null)
            => new() { Name = name, Kind = kind, Layer = layer, RegionA = a, RegionB = b, ValueDbu = Um(um) };
        tech.DrcRules.AddRange([
            R("M1.W",  DrcRuleKind.MinWidth,      M1,   4),
            R("P.W",   DrcRuleKind.MinWidth,      Post, 4),
            R("P.E1",  DrcRuleKind.MinEnclosure,  M1,   1.6, "1/0", "not_interacting(3/0, 7/0)"),
            R("P.E2",  DrcRuleKind.MinEnclosure,  M2,   1.1,   "2/0", "3/0"),
            R("M2.E",  DrcRuleKind.MinEnclosure,  M1,   1.6, "1/0", "not(2/0, 5/0)"),
            R("L.P",   DrcRuleKind.MinSeparation, Lift, 1,   "5/0", "3/0"),
            R("L.P0",  DrcRuleKind.MustBeEmpty,   Lift, 0,   "and(5/0, 3/0)"),
            R("B.Wmin", DrcRuleKind.MinWidth,     M2,   8,   "and(2/0, 5/0)"),
            R("B.Wmax", DrcRuleKind.MaxWidth,     M2,   16,  "and(2/0, 5/0)"),
            R("B.Lmax", DrcRuleKind.MaxLength,    M2,   45,  "and(2/0, 5/0)"),
        ]);
        return tech;
    }

    private static PCellResult Draw(string id, Technology tech, params (string Name, PCellValue Value)[] values)
    {
        Assert.True(PCellRegistry.TryGet(id, out var generate));
        return generate(values.ToDictionary(v => v.Name, v => v.Value), tech, PCellLayerSelection.Default);
    }

    /// <summary>The top plate's metal, lifted by its stackup entry and joined to the bottom plate's by one via, is the bridge
    /// metal, and the bridge models read the height the entry states, in air.</summary>
    [Fact]
    public void ALiftedTopPlateMetal_IsTheBridgeMetal_AtItsStatedHeightInAir()
    {
        var stack = MmicStackResolver.Resolve(Process());
        Assert.True(stack.TopPlateIsBridge);
        Assert.Equal(("Metal1", "Metal2", "Post", "Lift"), (stack.BaseMetal?.Name, stack.BridgeMetal?.Name, stack.BridgeVia?.Name, stack.BridgeLift?.Name));
        Assert.Equal((1.5e-6, 1.0), (stack.BridgeHeightMeters, stack.BridgeEpsR));
    }

    /// <summary>A planar EM run lifts the upper metal where the lift is drawn: onto a level of its own at the stated clear
    /// height above the lower metal, joined to the rest by a post each side, so a crossing is an air bridge rather than a
    /// film capacitor.</summary>
    [Fact]
    public void APlanarRun_LiftsTheUpperMetalOverTheLift_ToItsStatedHeight()
    {
        RectShape R(LayerKey l, double x1, double y1, double x2, double y2) =>
            new() { Layer = l, X1 = Um(x1), Y1 = Um(y1), X2 = Um(x2), Y2 = Um(y2) };
        LabelShape P(LayerKey l, double x, double y, string t) =>
            new() { Layer = l, X = Um(x), Y = Um(y), Text = t, Height = Um(2), IsPort = true };
        LayoutShape[] shapes =
        [
            R(M1, -150, -5, 150, 5), R(M2, -5, -150, 5, 150), R(Lift, -10, -8, 10, 8),
            P(M1, -150, 0, "1"), P(M2, 0, -150, "2"),
        ];
        var r = PlanarExtractor.Extract(shapes, Process(), (int)LayoutUnits.DefaultDbuPerMicron, 10e9);
        Assert.True(r.Ok, r.Refusal);
        var layers = r.Problem!.Layers;
        Assert.Equal(["Metal1", "Metal2", "Metal2" + PlanarExtractor.BridgeLevelSuffix], layers.Select(l => l.Name));
        Assert.Equal(1.5e-6, layers[2].ZM - layers[0].ZM, 9);                  // Metal1 sheets on its top
        Assert.Single(r.Problem.ViaList, v => v.LowerLayerIndex == 1 && v.UpperLayerIndex == 2);
    }

    /// <summary>The 3D view lifts the same metal: the crossing is a span at the stated clear height over Metal1, a post
    /// standing on Metal2 each side of the lift, and no nitride under the span.</summary>
    [Fact]
    public void A3dView_LiftsTheUpperMetalOverTheLift_ToItsStatedHeight()
    {
        RectShape R(LayerKey l, double x1, double y1, double x2, double y2) =>
            new() { Layer = l, X1 = Um(x1), Y1 = Um(y1), X2 = Um(x2), Y2 = Um(y2) };
        var tech = Process();
        var view = new LayoutView { DbuPerMicron = (int)LayoutUnits.DefaultDbuPerMicron };
        view.Shapes.AddRange([R(M1, -150, -5, 150, 5), R(M2, -5, -150, 5, 150), R(Lift, -10, -8, 10, 8)]);
        var r = Em3dLayoutSolids.From(new EmLayoutSource("/nowhere/x.clay", view, tech, (int)LayoutUnits.DefaultDbuPerMicron),
                                      tech, null, new Em3dLayoutSolidsOptions(10e9, 20, Instance: true));
        Assert.True(r.Ok, r.Refusal);
        double Bottom(string name) => r.Solids.Where(s => s.Name == name).Select(s => ((Em3dExtrudedPolygon)s.Primitive).ZBottom)
                                     .Concat(r.Sheets.Where(s => s.Name == name).Select(s => s.Z)).Single();
        double m1Top = r.Solids.Where(s => s.Name.StartsWith("Metal1/", StringComparison.Ordinal))
                               .Select(s => ((Em3dExtrudedPolygon)s.Primitive).ZTop)
                               .Concat(r.Sheets.Where(s => s.Name.StartsWith("Metal1/", StringComparison.Ordinal)).Select(s => s.Z)).Max();
        Assert.Equal(1.5e-6, Bottom("Metal2/bridge/1") - m1Top, 9);
        Assert.Equal(2, r.Solids.Count(s => s.Name.StartsWith("Metal2/bridge post/", StringComparison.Ordinal)));
        Assert.DoesNotContain(r.Solids, s => s.Name.Contains("Nitride", StringComparison.Ordinal) &&
                                             s.Primitive is Em3dExtrudedPolygon e && e.Outline.Any(q => Math.Abs(q.Y) < 7e-6));
    }

    /// <summary>A bridge drawn as several overlapping shapes is one bridge, and no two of its solids, nor one of them and the
    /// metal it lands on, share a volume. One whose underside is at the landing metal's top is a single piece reaching over
    /// both landings; one higher or lower is met by a post on each.</summary>
    [Theory]
    [InlineData(1.5, 2)]
    [InlineData(2.2, 0)]   // the landing metal's top is 2.2 um over Metal1
    [InlineData(3.0, 2)]
    public void ABridgeDrawnInOverlappingShapes_IsOnePieceSharingNoVolume(double heightUm, int posts)
    {
        RectShape R(LayerKey l, double x1, double y1, double x2, double y2) =>
            new() { Layer = l, X1 = Um(x1), Y1 = Um(y1), X2 = Um(x2), Y2 = Um(y2) };
        var tech = Process();
        tech.Stackup.Layers[0].BridgeHeightDbu = Um(heightUm);
        var view = new LayoutView { DbuPerMicron = (int)LayoutUnits.DefaultDbuPerMicron };
        view.Shapes.AddRange([R(M1, -150, -5, 150, 5), R(Lift, -10, -8, 10, 8),
                              R(M2, -5, -150, 5, 150), R(M2, -5, -60, 5, 60), R(M2, -4, -150, 4, -2)]);
        var r = Em3dLayoutSolids.From(new EmLayoutSource("/nowhere/x.clay", view, tech, (int)LayoutUnits.DefaultDbuPerMicron),
                                      tech, null, new Em3dLayoutSolidsOptions(null, 20, Instance: true));
        Assert.True(r.Ok, r.Refusal);
        var metal = r.Solids.Where(s => s.Name.StartsWith("Metal2/", StringComparison.Ordinal))
                            .Select(s => (s.Name, E: (Em3dExtrudedPolygon)s.Primitive)).ToList();
        Assert.Single(metal, m => m.Name.StartsWith("Metal2/bridge/", StringComparison.Ordinal));
        Assert.Equal(posts, metal.Count(m => m.Name.StartsWith("Metal2/bridge post/", StringComparison.Ordinal)));
        Assert.Equal(3 + posts, metal.Count);
        for (int i = 0; i < metal.Count; i++)
            for (int j = i + 1; j < metal.Count; j++)
            {
                var (a, b) = (metal[i].E, metal[j].E);
                double y = Math.Min(a.Outline.Max(q => q.Y), b.Outline.Max(q => q.Y)) - Math.Max(a.Outline.Min(q => q.Y), b.Outline.Min(q => q.Y));
                double z = Math.Min(a.ZTop, b.ZTop) - Math.Max(a.ZBottom, b.ZBottom);
                Assert.False(y > 1e-10 && z > 1e-10, $"{metal[i].Name} and {metal[j].Name} overlap");
            }
    }

    /// <summary><c>SheetAt: Top</c> places the planar sheet of a capacitor's lower plate. Solid metal stands on the dielectric below it,
    /// with that dielectric level with its underside; metal modelled as a sheet still has the dielectric up to the sheet.</summary>
    [Fact]
    public void SheetAtTop_DoesNotSinkSolidMetalIntoTheSubstrate()
    {
        RectShape R(LayerKey l, double x1, double y1, double x2, double y2) =>
            new() { Layer = l, X1 = Um(x1), Y1 = Um(y1), X2 = Um(x2), Y2 = Um(y2) };
        var tech = Process();
        var view = new LayoutView { DbuPerMicron = (int)LayoutUnits.DefaultDbuPerMicron };
        view.Shapes.AddRange([R(M1, -150, -20, 150, 20), R(M2, -15, -15, 15, 15)]);
        (double Substrate, double Metal, double FilmTop, double Plate) At(Em3dConductorMode mode)
        {
            var r = Em3dLayoutSolids.From(new EmLayoutSource("/nowhere/x.clay", view, tech, (int)LayoutUnits.DefaultDbuPerMicron),
                                          tech, null, new Em3dLayoutSolidsOptions(10e9, 20, Instance: true) { Conductors = mode });
            Assert.True(r.Ok, r.Refusal);
            Em3dExtrudedPolygon? Solid(string start) => r.Solids.Where(s => s.Name.StartsWith(start, StringComparison.Ordinal))
                                                                .Select(s => s.Primitive).OfType<Em3dExtrudedPolygon>().FirstOrDefault();
            double Under(string start) => Solid(start)?.ZBottom ?? r.Sheets.First(s => s.Name.StartsWith(start, StringComparison.Ordinal)).Z;
            return (Solid("GaAs")!.ZTop, Under("Metal1"), Solid("Nitride")!.ZTop, Under("Metal2"));
        }
        var solid = At(Em3dConductorMode.Solids);
        Assert.Equal(solid.Metal, solid.Substrate, 12);
        Assert.Equal(solid.Plate, solid.FilmTop, 12);
        Assert.Equal(1.7e-6, solid.Plate - solid.Metal, 12);          // the lower metal and the film, so the film alone is the gap
        var sheet = At(Em3dConductorMode.Sheets);
        Assert.Equal(sheet.Metal, sheet.Substrate, 12);
        Assert.Equal(0.2e-6, sheet.Plate - sheet.Metal, 12);
    }

    /// <summary>A bridge stands in air over the top metal and is not the top metal: a 3D view's default air box pads its sides as
    /// it does with the same metal drawn flat, not by the wavelength.</summary>
    [Fact]
    public void ABridge_LeavesA3dViewsDefaultSidePaddingAsItWas()
    {
        string root = Directory.CreateTempSubdirectory("bridge-box-").FullName;
        try
        {
            double Side(double? heightUm)
            {
                string ws = Path.Combine(root, heightUm is null ? "flat" : "h" + heightUm);
                Directory.CreateDirectory(ws);
                var tech = Process();
                if (heightUm is { } h) tech.Stackup.Layers[0].BridgeHeightDbu = Um(h);
                else tech.Stackup.Layers[0].BridgeWithLayer = null;
                TechPersistence.SaveToFile(Path.Combine(ws, "tech.ctech"), tech);
                WorkspacePersistence.SaveToFile(Path.Combine(ws, ".cws"), new CwsFile { DefaultTechRef = "tech.ctech" });
                RectShape R(LayerKey l, double x1, double y1, double x2, double y2) =>
                    new() { Layer = l, X1 = Um(x1), Y1 = Um(y1), X2 = Um(x2), Y2 = Um(y2) };
                var view = new LayoutView { DbuPerMicron = (int)LayoutUnits.DefaultDbuPerMicron };
                view.Shapes.AddRange([R(M1, -150, -5, 150, 5), R(M2, -5, -150, 5, 150), R(Lift, -10, -8, 10, 8)]);
                string cell = CellFolder.CreateCellFolder(ws, "X");
                CellCreate.WriteLayoutView(cell, "X", view);
                var setup = new EmSetup { Name = "s", Solver3D = Em3dSolverId.Palace, Frequency = new FrequencySpec("2", "14", 2, SweepKind.Linear, "GHz", "GHz") };
                var doc = new C3dDocument
                {
                    DbuPerMicron = (int)LayoutUnits.DefaultDbuPerMicron, TechRef = "../../tech.ctech",
                    Instances = [new C3dInstance { Name = "U1", CellRef = "..", View = C3dInstanceView.Layout }],
                };
                var e = C3dElaborator.ElaborateOnce(doc, Path.Combine(cell, "3d", "X.c3d"), Path.Combine(ws, ".cws"));
                Assert.Equal(heightUm is not null, e.BridgeObjects.Count > 0);
                var box = C3dProblemAssembly.AirBox(setup, e, out string? refusal);
                Assert.Null(refusal);
                return box!.Max.X - e.ModelledExtent()!.Value.X1;
            }
            double flat = Side(null);
            Assert.Equal(flat, Side(1.5), 9);
            Assert.Equal(flat, Side(2.2), 9);
            Assert.Equal(flat, Side(3.0), 9);
        }
        finally { Directory.Delete(root, true); }
    }

    /// <summary>The capacitor leaves its top plate on the lift from the plate's own edge, so the capacitor the rules see is
    /// exactly the drawn W×L, and no via lands inside it.</summary>
    [Fact]
    public void TheCapacitor_IsExactlyWTimesL_AndExitsOnTheLift()
    {
        var tech = Process();
        long area = Um(40) * Um(30);
        tech.DrcRules.Add(new DrcRule { Name = "CAP", Kind = DrcRuleKind.MustBeEmpty, Layer = M2, RegionA = $"with_area({Cap}, {area}, {area})" });
        var art = Draw("MIMCAP", tech, ("W", PCellValue.Real(40e-6)), ("L", PCellValue.Real(30e-6)));
        var found = DrcEngine.Run(art.Shapes, tech).Violations;
        Assert.Single(found, v => v.RuleName == "CAP");
        Assert.True(found.All(v => v.RuleName == "CAP"), string.Join("; ", found.Select(v => $"{v.RuleName} at {v.Marker}")));
        Assert.Null(art.Diagnostics);
    }

    /// <summary>Both spirals and the air bridge cross on the lift and land on posts inside pads their enclosures fit: no rule
    /// fires, and no capacitor is formed anywhere.</summary>
    [Theory]
    [InlineData("SPIRAL")]
    [InlineData("OSPIRAL")]
    [InlineData("AIRBRIDGE")]
    public void TheBridgedParts_MeetTheRules_AndFormNoCapacitor(string id)
    {
        var tech = Process();
        tech.DrcRules.Add(new DrcRule { Name = "CAP", Kind = DrcRuleKind.MustBeEmpty, Layer = M2, RegionA = Cap });
        var art = id == "AIRBRIDGE"
            ? Draw(id, tech, ("L", PCellValue.Real(30e-6)), ("W", PCellValue.Real(10e-6)), ("Wu", PCellValue.Real(10e-6)))
            : Draw(id, tech, ("N", PCellValue.Real(1.5)), ("W", PCellValue.Real(10e-6)), ("S", PCellValue.Real(10e-6)), ("Din", PCellValue.Real(60e-6)));
        var found = DrcEngine.Run(art.Shapes, tech).Violations;
        Assert.True(found.Count == 0, $"{id}: " + string.Join("; ", found.Select(v => $"{v.RuleName} at {v.Marker}")));
        Assert.Contains(art.Shapes, s => s.Layer == Lift);
    }

    /// <summary>An escape longer than the process allows over its lift says so on the cell, in micrometres.</summary>
    [Fact]
    public void ASpiralWhoseEscapeIsTooLong_SaysSo()
    {
        var art = Draw("SPIRAL", Process(), ("N", PCellValue.Real(3.5)), ("W", PCellValue.Real(10e-6)), ("S", PCellValue.Real(10e-6)));
        Assert.Contains(art.Diagnostics ?? [], d => d.Contains("longer than the process's 45 µm", StringComparison.Ordinal));
    }

    /// <summary>A lift naming no drawing layer is an error; on a dielectric it is ignored and warned.</summary>
    [Fact]
    public void ABridgeLift_IsValidated()
    {
        var tech = Process();
        tech.Stackup.Layers[0].BridgeWithLayer = "Nowhere";
        tech.Stackup.Layers[1].BridgeWithLayer = "Lift";
        var ids = TechValidation.Analyze(tech).Select(p => p.Id).ToList();
        Assert.Contains(TechValidation.Ids.BridgeWithLayerInvalid, ids);
        Assert.Contains(TechValidation.Ids.BridgeWithLayerIgnored, ids);
    }
}
