using CircuitRF.Core.Packages;
using CircuitRF.Design.Cells;
using CircuitRF.Design.Em3d;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine.Em3d;

namespace CircuitRF.Ui.Tests.Packages;

/// <summary>The bodies a placed layout's packages have in a 3D view.</summary>
public sealed class PackageBodyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-pkg3d-" + Guid.NewGuid().ToString("N")[..10]);
    public PackageBodyTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    private const double Mm = 1e-3, Tol = 1e-9;

    [Fact]
    public void EveryTypesSolidsMeasureItsTable_AndEachLeadStandsOnItsOwnLand()
    {
        var tech = ShippedTechnologies.Load("pcb-2layer_FR-4_70mil_1oz");
        foreach (var b in PackageBodies.All)
        {
            var solids = PackageSolids.Of(b);
            var all = solids.Select(s => Em3dProblem.Bounds(s.Primitive)).ToList();
            Assert.Equal(0, all.Min(q => q.Item3), Tol);
            Assert.Equal((double)b.HeightMm * Mm, all.Max(q => q.Item6), Tol);
            var body = solids.Where(s => !s.IsMetal && s.Role != Em3dRole.Air).Select(s => Em3dProblem.Bounds(s.Primitive)).ToList();
            Assert.Equal((double)b.BodyXMm * Mm, body.Max(q => q.Item4) - body.Min(q => q.Item1), Tol);
            Assert.Equal((double)b.BodyYMm * Mm, body.Max(q => q.Item5) - body.Min(q => q.Item2), Tol);
            if (b.SpanMm > 0)
            {
                var leads = solids.Where(s => b.Leads.Any(l => l.Name == s.Name && l.Side is SmtSide.Top or SmtSide.Bottom)).Select(s => Em3dProblem.Bounds(s.Primitive)).ToList();
                Assert.Equal((double)b.SpanMm * Mm, leads.Max(q => q.Item5) - leads.Min(q => q.Item2), Tol);
            }

            // Named as the component's pins are: what a footprint, a bond wire and the schematic all speak of.
            var type = PackageTypes.Find(b.Name)!;
            Assert.Equal(type.Leads.Select(l => l.Name), b.Leads.Select(l => l.Name));
            Assert.Equal(type.PadName, b.PadName);
            Assert.All(solids, s => Assert.NotNull(PackageSolids.Materials.FindMaterial(s.Material)));
            if (b.Cutout) continue;

            var r = ChipLandPatternGenerator.Generate(FootprintRef.All.Single(f => f.PackageName == b.Name), tech, PCellLayerSelection.Default);
            foreach (var s in solids.Where(s => s.IsMetal))
            {
                var m = Em3dProblem.Bounds(s.Primitive);
                var land = r.Shapes.First(q => q.Pin == s.Name && q.Layer == r.Pins[0].Layer);
                var box = LayoutGeometry.BboxOf(land);
                Assert.True(m.Item1 < box.MaxX * 1e-9 && m.Item4 > box.MinX * 1e-9 && m.Item2 < box.MaxY * 1e-9 && m.Item5 > box.MinY * 1e-9, $"{b.Name} {s.Name}");
                Assert.Equal(0, m.Item3, Tol);
            }
        }
    }

    /// <summary>The same package four ways: lead 1 is over land 1, on the copper's outer face, and the body is on the far side of it.</summary>
    [Fact]
    public void ABodyFollowsItsPlacement()
    {
        string board = Board([At(0, 0), At(10, 0, deg: 90), At(20, 0, mirror: true), At(30, 0, bottom: true), At(40, 0, cols: 2)]);
        var e = Elaborate(board, C3dPackageBodies.Shown);
        Assert.True(e.Ok, string.Join(" ", e.Refusals));
        Assert.Equal(["U1/@0", "U1/@1", "U1/@2", "U1/@3", "U1/@4[0,0]", "U1/@4[0,1]"], e.Packages.Select(p => p.Path));
        var view = LayoutPersistence.LoadFromFile(board);
        foreach (var p in PlacedPackages.Of(view, board, Tech()))
        {
            var lead = Bounds(e, $"U1/{p.Path}/1");
            var body = Bounds(e, $"U1/{p.Path}/body");
            // Land 1's place in the layout, from the cell's own pin through the flatten's transform.
            var cell = CellLayoutResolver.Resolve(p.Placement, Path.GetDirectoryName(board)!, Tech()).View!;
            var pin = cell.Pins.Single(q => q.Name == "1");
            var (x, y) = LayoutInstanceTransform.TransformPoint(pin.X, pin.Y, p.Placement, 0, 0);
            Assert.True(lead.Item1 <= x * 1e-9 + Tol && lead.Item4 >= x * 1e-9 - Tol && lead.Item2 <= y * 1e-9 + Tol && lead.Item5 >= y * 1e-9 - Tol, p.Path);
            // The land is a piece of the layout's copper, and the lead touches its outer face.
            var land = e.Solids.Where(s => s.Role == Em3dRole.Conductor && !s.Name.Contains('@')).Select(s => Em3dProblem.Bounds(s.Primitive))
                        .Single(q => q.Item1 < x * 1e-9 && q.Item4 > x * 1e-9 && q.Item2 < y * 1e-9 && q.Item5 > y * 1e-9 && (q.Item3 < 0.5e-3) == p.OnBottom);
            Assert.Equal(p.OnBottom ? land.Item3 : land.Item6, p.OnBottom ? lead.Item6 : lead.Item3, Tol);
            Assert.Equal(p.OnBottom, body.Item3 < land.Item3);
        }
    }

    /// <summary>Shown changes no run; In solve puts the body in it, says so once, and does not let a component port replace the part too.</summary>
    [Fact]
    public void ShownChangesNoRun_InSolveIsInIt()
    {
        string board = Board([At(0, 0)], named: "PKG1");
        var hidden = Problem(board, C3dPackageBodies.Hidden);
        var shown = Problem(board, C3dPackageBodies.Shown);
        var solved = Problem(board, C3dPackageBodies.InSolve);
        Assert.True(hidden.Problem is not null, hidden.Refusal);
        Assert.Equal(Text(hidden.Problem!), Text(shown.Problem!));
        Assert.Equal(hidden.Notes, shown.Notes);

        Assert.True(solved.Problem is not null, solved.Refusal);
        Assert.Equal(22, solved.Problem!.Solids.Count - hidden.Problem!.Solids.Count);   // the body, 20 leads and the pad
        Assert.Single(solved.Notes, n => n.Contains("L and C to 0"));
        // Mold fills: everything the board has wins over it; the leads win over the mold.
        var by = Em3dPrecedence.Of(solved.Problem);
        int mold = by.Of(solved.Problem.Solids.Single(s => s.Name == "U1/PKG1/body"));
        Assert.All(solved.Problem.Solids.Where(s => s.Name != "U1/PKG1/body"), s => Assert.True(by.Of(s) > mold, s.Name));

        var both = Problem(board, C3dPackageBodies.InSolve, s => s.ComponentPorts = [new EmComponentPort("PKG1")]);
        Assert.Contains("U1/PKG1", both.Refusal);
        Assert.Contains("component port", both.Refusal);
    }

    /// <summary>A technology with no mold compound, and a copper of its own, keeps both its materials and their names.</summary>
    [Fact]
    public void ThePackageBringsItsMaterials()
    {
        var tech = Tech();
        var copper = tech.FindMaterial("Copper")!;
        tech.MaterialLibraries = [];   // its own copper, and no library to take the rest from
        tech.Materials = [new TechMaterial { Name = "Copper", Sigma20 = 4e7, Alpha20 = copper.Alpha20 }, .. tech.Materials.Where(m => m.Name is not "Copper")];
        string board = Board([At(0, 0)], tech: tech);
        var e = Elaborate(board, C3dPackageBodies.Shown);
        Assert.True(e.Ok, string.Join(" ", e.Refusals));
        string Of(string solid) => e.Solids.Single(s => s.Name == solid).Material;
        Assert.Equal("Mould compound (generic)", Of("U1/@0/body"));
        Assert.Equal("Copper@package", Of("U1/@0/1"));
        Assert.Contains(e.Materials, m => m.Name == "Copper" && m.SigmaSm < 4.1e7);
        Assert.DoesNotContain(e.Notes, n => n.Contains("different values"));

        var flat = C3dHierarchy.FlattenOne(Doc(C3dPackageBodies.Shown), C3dPath(board), 0, e,
                                            TechPersistence.LoadFromFile(Path.Combine(_root, "tech.ctech")), new TechnologyCache(), Path.Combine(_root, ".cws"));
        Assert.Contains(flat.MissingMaterials, m => m.Name == "Mould compound (generic)");
    }

    /// <summary>A cutout type's lands: one per lead in the component's order, under the lead's end, clear of the opening and of each other.</summary>
    [Fact]
    public void EveryCutoutTypesLandsCarryItsLeads_ClearOfTheOpening()
    {
        var tech = ShippedTechnologies.Load("pcb-4layer_FR-4_62mil_1oz");
        var edge = Em3dGenerator.BoardOutlineLayers(tech);
        foreach (var f in FootprintRef.All.Where(f => f.Cutout is not null))
        foreach (var density in new[] { DensityLevel.Most, DensityLevel.Nominal, DensityLevel.Least })
        {
            var (b, at) = (f.Cutout!, $"{f.Code} {density}");
            var r = ChipLandPatternGenerator.Generate(f with { Density = density }, tech, PCellLayerSelection.Default);
            Assert.Null(r.Diagnostics);
            var opening = Assert.Single(r.Shapes, BoardShape.IsPackageOpening);
            Assert.Contains(opening.Layer, edge);
            var hole = LayoutClipper.ToClipperPaths(opening, 100);
            var box = LayoutGeometry.BboxOf(opening);
            Assert.True(box.MaxX >= (long)(Math.Max(b.BodyXMm, b.SlugXMm) / 2 * 1_000_000) + 150_000 && box.MaxY >= (long)(Math.Max(b.BodyYMm, b.SlugYMm) / 2 * 1_000_000) + 150_000, at);

            Assert.Equal(b.Leads.Select(l => l.Name), r.Pins.Select(p => p.Name));
            Assert.Equal(PackageTypes.Find(b.Name)!.BoardPinCount, r.Pins.Count);
            var pins = r.Pins.Select(p => new LayoutPin { Name = p.Name, X = p.X, Y = p.Y, Layer = p.Layer }).ToList();
            var lands = r.Shapes.Where(s => s.Layer == r.Pins[0].Layer).Select(s => LayoutClipper.ToClipperPaths(s, 100)).ToList();
            Assert.Equal(b.Leads.Count, lands.Count);
            for (int k = 0; k < lands.Count; k++)
            {
                Assert.Same(pins[k], SchematicLayoutOrientation.CellPinFor(k + 1, pins));
                Assert.True(Holds(lands[k], pins[k].X, pins[k].Y), at);
                var l = b.Leads[k];
                long endY = (long)((l.Side == SmtSide.Bottom ? l.Plan.Min(q => q.Y) + 0.01m : l.Plan.Max(q => q.Y) - 0.01m) * 1_000_000);
                Assert.True(Holds(lands[k], (long)(l.CentreMm * 1_000_000), endY), $"{at} lead {l.Name}");
                Assert.Empty(Clipper2Lib.Clipper.Intersect(Clipper2Lib.Clipper.InflatePaths(lands[k], 50_000, Clipper2Lib.JoinType.Miter, Clipper2Lib.EndType.Polygon), hole, Clipper2Lib.FillRule.NonZero));
                for (int j = 0; j < k; j++) Assert.Empty(Clipper2Lib.Clipper.Intersect(lands[j], lands[k], Clipper2Lib.FillRule.NonZero));
            }
        }
        static bool Holds(Clipper2Lib.Paths64 land, long x, long y)
            => land.Any(p => Clipper2Lib.Clipper.PointInPolygon(new Clipper2Lib.Point64(x, y), p) != Clipper2Lib.PointInPolygonResult.IsOutside);
    }

    /// <summary>The laminate and every plane have the hole, with a board outline drawn and without one.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void AnOpeningGoesThroughTheWholeBoard(bool outlined)
    {
        _tech = ShippedTechnologies.Load("pcb-4layer_FR-4_62mil_1oz");
        RectShape Sheet(LayerKey layer, long hx, long hy) => new() { Layer = layer, X1 = -hx, Y1 = -hy, X2 = hx, Y2 = hy };
        var planes = _tech.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).Skip(1).Select(l => Sheet(l.DrawingLayers[0], 25_000_000, 18_000_000)).ToList();
        if (outlined) planes.Add(Sheet(_tech.Layers.First(l => Em3dGenerator.BoardOutlineLayers(_tech).Contains(l.Key)).Key, 27_000_000, 20_000_000));
        ViaShape Via(long x) => new() { Layer = _tech.Stackup.Layers.First(l => l.Kind == StackupKind.Via).DrawingLayers[0], X = x, Y = 0, DrillSize = 300_000, PadSize = 600_000 };
        string board = Board([At(0, 0)], "PKG1", footprint: "smt:TO-248-4@N", drawn: [.. planes, Via(5_000_000), Via(20_000_000)]);
        var e = Elaborate(board, C3dPackageBodies.Shown);
        Assert.True(e.Ok, string.Join(" ", e.Refusals));

        var boardSolids = e.Solids.Where(s => !s.Name.StartsWith("U1/PKG1/", StringComparison.Ordinal)).ToList();
        var slabs = boardSolids.Where(s => s.Role == Em3dRole.Dielectric).ToList();
        Assert.True(slabs.Count >= 3);
        var copper = boardSolids.Where(s => s.Role == Em3dRole.Conductor && Em3dProblem.Bounds(s.Primitive) is var q && q.Item4 - q.Item1 > 0.04).ToList();
        Assert.Equal(3, copper.Count);
        Assert.All(slabs.Concat(copper), s => Assert.Single(((Em3dExtrudedPolygon)s.Primitive).Holes));
        Assert.Single(boardSolids.Where(s => s.Name.Contains("via/")).Select(s => s.Name.Replace("/fill", "")).Distinct());   // the other is drilled where there is no board

        // The flange comes through the hole and the leads lie on the copper.
        var top = boardSolids.Where(s => s.Role == Em3dRole.Conductor).Max(s => Em3dProblem.Bounds(s.Primitive).Item6);
        Assert.All(new[] { "G1", "G2", "D2", "D1" }, n => Assert.Equal(top, Bounds(e, $"U1/PKG1/{n}").Item3, Tol));
        Assert.True(Bounds(e, "U1/PKG1/S").Item3 < top - 1e-3);
    }

    // ── fixtures ────────────────────────────────────────────────────────────────────────────────

    private Technology? _tech;
    private Technology Tech() => _tech ??= ShippedTechnologies.Load("pcb-2layer_FR-4_70mil_1oz");

    private static LayoutInstance At(double xMm, double yMm, double deg = 0, bool mirror = false, bool bottom = false, int cols = 1) => new()
    {
        X = (long)(xMm * 1e6), Y = (long)(yMm * 1e6), RotationDegrees = deg, MirrorX = mirror || bottom,
        Side = bottom ? PlacementSide.Bottom : PlacementSide.Top, Cols = cols, PitchX = 8_000_000, Rows = 1,
    };

    private string Board(IReadOnlyList<LayoutInstance> placed, string? named = null, Technology? tech = null, string footprint = "smt:QFN-4x4-20@N",
                         IEnumerable<LayoutShape>? drawn = null)
    {
        _tech = tech ?? Tech();
        TechPersistence.SaveToFile(Path.Combine(_root, "tech.ctech"), _tech);
        WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = "tech.ctech" });
        string dir = CellFolder.CreateCellFolder(_root, "Board");
        string cell = GeneratedCellStore.GetOrCreate(_root, footprint, new Dictionary<string, PCellValue>(), _tech, null, PCellLayerSelection.Default, out _);
        var view = new LayoutView { DbuPerMicron = 1000 };
        string layoutDir = CellHierarchy.LayoutBaseDirOf(dir);
        foreach (var i in placed)
        {
            i.CellRef = ExternalCellRef.MakeCellRef(layoutDir, cell);
            if (named is not null) i.RefDes = named;
            view.Instances.Add(i);
        }
        view.Shapes.AddRange(drawn ?? []);
        return CellCreate.WriteLayoutView(dir, "Board", view);
    }

    private static C3dDocument Doc(C3dPackageBodies bodies) => new()
    {
        Instances = [new C3dInstance { Name = "U1", CellRef = "../../Board", View = C3dInstanceView.Layout, PackageBodies = bodies }],
    };

    private string C3dPath(string board) => Path.Combine(_root, "View", "3d", "View.c3d");

    private C3dElaboration Elaborate(string board, C3dPackageBodies bodies)
        => C3dElaborator.ElaborateOnce(Doc(bodies), C3dPath(board), Path.Combine(_root, ".cws"));

    private static (double, double, double, double, double, double) Bounds(C3dElaboration e, string name)
        => Em3dProblem.Bounds(e.Solids.Single(s => s.Name == name).Primitive);

    private Em3dGenerationResult Problem(string board, C3dPackageBodies bodies, Action<EmSetup>? also = null)
    {
        var setup = new EmSetup { Solver3D = Em3dSolverId.Palace, Problem3D = Em3dProblemType.Eigenmode };
        also?.Invoke(setup);
        return C3dProblemAssembly.Assemble(setup, Doc(bodies), C3dPath(board), Path.Combine(_root, ".cws"));
    }

    private static string Text(Em3dProblem p) => System.Text.Json.JsonSerializer.Serialize(new
    {
        Solids = p.Solids.Select(s => $"{s.Name}|{s.Material}|{s.Order}|{Em3dProblem.Bounds(s.Primitive)}"),
        Sheets = p.Sheets.Select(s => $"{s.Name}|{s.Material}|{s.Order}|{s.Z}"),
        Materials = p.Materials.Select(m => $"{m}"), Box = $"{p.Boundary}",
    });
}
