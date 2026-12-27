// Parts mounted face down (docs/design/flip-chip.md): an asymmetric die with four pads on four nets, on a board, on its bottom, and inside a
// module that is itself face down. Plan positions and heights are worked out by hand.

using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Assembly;
using CircuitRF.Design.Layout.Drc;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Layout.Lvs;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.Layout.SchematicSync;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine.Em3d;
using CircuitRF.Ui.Layout;
using SkiaSharp;
using Xunit;

namespace CircuitRF.Ui.Tests;

public sealed class FlipChipTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-flip-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Technology _pcb = StarterTechnologies.Pcb2Layer(), _mmic = StarterTechnologies.MmicGaAs();

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    // The die's pads, µm: no turn or mirror of the four lands on itself.
    private static readonly (string Name, long X, long Y)[] Pads = [("1", -400, 200), ("2", 300, 250), ("3", 350, -200), ("4", -100, -250)];

    public FlipChipTests()
    {
        Directory.CreateDirectory(_root);
        _mmic.Layers.Add(new LayerDef { Key = new LayerKey(30, 0), Name = "Back" });
        _mmic.Stackup.Layers.Last(l => l.Kind == StackupKind.Conductor).DrawingLayers = [new LayerKey(30, 0)];
        _pcb.Materials.Add(new TechMaterial { Name = "Underfill", Epsr = 3.5 });
        foreach (var (file, tech) in new[] { ("pcb", _pcb), ("mmic", _mmic) }) TechPersistence.SaveToFile(Path.Combine(_root, file + ".ctech"), tech);
        WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = "pcb.ctech" });
        Cell("Die", "mmic", [.. Pads.Select(p => Square(1, p.X, p.Y, 40)), Rect(30, -500, -300, 500, 300)],
             [.. Pads.Select(p => Pin(p.Name, p.X, p.Y, 1)), Pin("B", 0, 0, 30)]);
    }

    private int BottomCopper => _pcb.Stackup.Layers.Last(l => l.Kind == StackupKind.Conductor).DrawingLayers[0].Layer;
    private double BoardTop => InsideParts.Bands(_pcb).Last(b => b.Layer.Kind == StackupKind.Conductor).TopNm * 1e-9;
    private double DieHeight => InsideParts.Bands(_mmic).First(b => b.Layer.Name == "Metal1").TopNm * 1e-9;

    private static RectShape Rect(int layer, long x1, long y1, long x2, long y2)
        => new() { Layer = new LayerKey(layer, 0), X1 = x1 * 1000, Y1 = y1 * 1000, X2 = x2 * 1000, Y2 = y2 * 1000 };
    private static RectShape Square(int layer, long x, long y, long half) => Rect(layer, x - half, y - half, x + half, y + half);
    private static LayoutPin Pin(string name, long x, long y, int layer)
        => new() { Name = name, X = x * 1000, Y = y * 1000, WidthDbu = 10_000, Layer = new LayerKey(layer, 0) };
    private static LayoutInstance Place(string cell, string des, long x = 0, long y = 0, double turn = 0, bool mirror = false, bool faceDown = false, bool bottom = false)
        => new() { CellRef = $"../../{cell}", X = x * 1000, Y = y * 1000, Mag = 1, RefDes = des, RotationDegrees = turn, MirrorX = mirror, FaceDown = faceDown,
                   Side = bottom ? PlacementSide.Bottom : PlacementSide.Top };

    private string Cell(string name, string tech, LayoutShape[] shapes, LayoutPin[] pins, params LayoutInstance[] placed)
    {
        string dir = CellFolder.CreateCellFolder(_root, name), sub = CellFolder.SubFolderPath(dir, ViewType.Layout);
        Directory.CreateDirectory(sub);
        var view = new LayoutView { DbuPerMicron = 1000, TechRef = $"../../{tech}.ctech" };
        view.Shapes.AddRange(shapes);
        view.Pins.AddRange(pins);
        view.Instances.AddRange(placed);
        string clay = Path.Combine(sub, name + ".clay");
        LayoutPersistence.SaveToFile(clay, view);
        if (pins.Length > 0)
        {
            string drawn = CellFolder.SubFolderPath(dir, ViewType.Symbol);
            Directory.CreateDirectory(drawn);
            SymbolPersistence.SaveToFile(Path.Combine(drawn, name + ".csym"),
                new Symbol(primitives: [new LinePrimitive(SymbolColorRole.SymbolLine, SymbolStrokeTier.Normal, -100, 0, 100, 0)],
                           pins: [.. pins.Select((q, i) => new SymbolPin(400 * i - 200, 0, i + 1, q.Name))], portCount: pins.Length));
        }
        CellLayoutResolver.InvalidateUnder(_root);
        return clay;
    }

    private static string CellOf(string clay) => Path.GetDirectoryName(Path.GetDirectoryName(clay))!;

    private C3dElaboration View3d(string cell, Action<C3dDocument, C3dInstance>? edit = null)
    {
        string dir = CellFolder.SubFolderPath(CellFolder.CreateCellFolder(_root, "View"), ViewType.ThreeD);
        Directory.CreateDirectory(dir);
        var doc = new C3dDocument { DbuPerMicron = 1000, TechRef = "../../pcb.ctech" };
        doc.Instances.Add(new C3dInstance { Name = "U1", CellRef = $"../../{cell}", View = C3dInstanceView.Layout });
        edit?.Invoke(doc, doc.Instances[0]);
        return new C3dElaborator().Elaborate(doc, Path.Combine(dir, "View.c3d"), Path.Combine(_root, ".cws"));
    }

    // Every pad of the die: its middle in plan, µm, and its lower and upper face, m.
    private static List<(double X, double Y, double Lo, double Hi)> PadSolids(C3dElaboration e, string part)
        => [.. e.Solids.Where(s => s.Name.StartsWith($"U1/{part}/Metal1", StringComparison.Ordinal)).Select(s =>
        {
            var b = Em3dProblem.Bounds(s.Primitive);
            return ((b.Item1 + b.Item4) / 2 * 1e6, (b.Item2 + b.Item5) / 2 * 1e6, b.Item3, b.Item6);
        })];

    private static void AssertPads(IEnumerable<(double X, double Y)> expected, IEnumerable<(double X, double Y, double Lo, double Hi)> pads, double lo)
    {
        var found = pads.ToList();
        Assert.Equal(4, found.Count);
        foreach (var (x, y) in expected) Assert.Contains(found, p => Math.Abs(p.X - x) < 1e-3 && Math.Abs(p.Y - y) < 1e-3);
        foreach (var p in found) { Assert.Equal(lo, p.Lo, 9); Assert.Equal(lo + 3e-6, p.Hi, 9); }
    }

    private Dictionary<string, int> Nets(string clay, string part)
    {
        var tech = TechPersistence.LoadFromFile(Path.Combine(_root, LayoutPersistence.LoadFromFile(clay).TechRef![6..]));
        var read = LayoutRead.Read(LayoutPersistence.LoadFromFile(clay), clay, CellOf(clay), tech);
        return read.Devices.Single(d => d.Designator == part).Terminals.ToDictionary(t => t.Name!, t => t.NetIndex);
    }

    // Four separate lands, each under where the pad of the same place in Pads lands, and which land is under which pin.
    private static LayoutShape[] Lands(int layer, params (long X, long Y)[] at) => [.. at.Select(p => Square(layer, p.X, p.Y, 45))];

    /// <summary>Face down on the board's top: x is reflected, the pads are on the copper and the back is up.</summary>
    [Fact]
    public void OnTheBoard()
    {
        (long X, long Y)[] at = [.. Pads.Select(p => (-p.X, p.Y))];
        string clay = Cell("Board", "pcb", Lands(1, at), [], Place("Die", "D1", mirror: true, faceDown: true));
        var e = View3d("Board");
        AssertPads(at.Select(p => ((double)p.X, (double)p.Y)), PadSolids(e, "D1"), BoardTop);
        var back = Em3dProblem.Bounds(e.Solids.Single(s => s.Name.StartsWith("U1/D1/Backside", StringComparison.Ordinal)).Primitive);
        Assert.Equal(BoardTop + DieHeight, back.Item6, 9);

        var part = Assert.Single(PackageBonds.WithParts(LayoutPersistence.LoadFromFile(clay), clay, _pcb).Parts.Parts);
        Assert.Equal((BoardTop, BoardTop + DieHeight), (part.RestsNm * 1e-9, part.TopNm * 1e-9));
        Assert.Equal(part.TopNm, part.TopAt(0, 0));   // a wire's foot is on the back

        var nets = Nets(clay, "D1");
        Assert.All(Pads, p => Assert.True(nets[p.Name] >= 0));
        Assert.Equal(4, Pads.Select(p => nets[p.Name]).Distinct().Count());
        Assert.DoesNotContain(nets["B"], Pads.Select(p => nets[p.Name]));
        Assert.Empty(ChipCells.CannotBeMade(LayoutPersistence.LoadFromFile(clay).Instances, Path.GetDirectoryName(clay)!, _pcb, 1000));
    }

    /// <summary>An array of a module cell with a flipped die in it: every die is a part in 3D, on its own lands.</summary>
    [Fact]
    public void AnArrayOfModulesHasADieInEach()
    {
        Bumped("Die", Landed(), Landed(), 25);
        Cell("Module", "pcb", [], [], Place("Die", "D1", mirror: true, faceDown: true));
        var modules = Place("Module", "M1", turn: 90);
        (modules.Rows, modules.Cols, modules.PitchX) = (1, 2, 3_000_000);
        string clay = Cell("Board", "pcb", [Rect(1, -5000, -5000, -4900, 5000)], [], modules);
        var parts = PackageBonds.WithParts(LayoutPersistence.LoadFromFile(clay), clay, _pcb).Parts.Parts;
        Assert.Equal(["M1[0,0]/D1", "M1[0,1]/D1"], parts.Select(p => p.Path));
        Assert.All(parts, p => Assert.Equal((4, true), (p.Joints.Count, p.Joints.All(j => j.End == BumpEnd.Joined))));
        Assert.Equal(["U1/M1[0,0]/D1", "U1/M1[0,1]/D1"], View3d("Board").Parts.Order());
    }

    /// <summary>A die in a cavity: its lands are on the metal it is set to stand on, with no mask, and new bumps under it are built there.</summary>
    [Fact]
    public void InACavityTheLandsAreOnItsFloor()
    {
        Bumped("Die", Landed(), Landed(), 25);
        var floor = _pcb.Stackup.Layers.Last(l => l.Kind == StackupKind.Conductor);
        var die = Place("Die", "D1", mirror: true, faceDown: true);
        die.StandsOn = floor.Name;
        string clay = Cell("Board", "pcb", [Rect(1, -5000, -5000, -4900, 5000)], [], die);
        var view = LayoutPersistence.LoadFromFile(clay);
        var lands = BumpLands.Of(view.Instances, Path.GetDirectoryName(clay)!, _pcb);
        Assert.Equal(4, lands.Count);
        Assert.All(lands, l => Assert.Contains(l.Layer, floor.DrawingLayers));
        Assert.All(Assert.Single(PackageBonds.WithParts(view, clay, _pcb).Parts.Parts).Joints, j => Assert.Equal(BumpEnd.Joined, j.End));
        Assert.Equal(floor.Name, ChipCells.ConductorUnder(_pcb, die)?.Name);
    }

    /// <summary>Add Bumps under a part offers no type that is built on the layout's other side.</summary>
    [Fact]
    public void ATypeOfTheOtherSideIsNotOfferedUnderAPart()
    {
        Assert.NotNull(BumpTypes.Install(_pcb, "Package ball 300", PlacementSide.Bottom));
        string clay = Path.Combine(CellFolder.SubFolderPath(Path.Combine(_root, "Die"), ViewType.Layout), "Die.clay");
        var here = new CircuitRF.Ui.Layout.BumpHome("here", _pcb, null, BumpTypes.OuterConductor(_pcb, PlacementSide.Top)!.Name);
        var plan = new CircuitRF.Ui.Layout.AddBumpsPlan(LayoutPersistence.LoadFromFile(clay), clay, [new("Die", _mmic, null), here]);
        Assert.DoesNotContain(plan.Types(here), t => t.Name == "Package ball 300");
        Assert.Equal("Cu pillar 75", plan.FirstType(here));
    }

    /// <summary>A line's two ends are two nets above the cell it is placed in: one level down and two, whether or not that cell has a schematic. A ground via in it still grounds its pad.</summary>
    [Theory, InlineData(false), InlineData(true)]
    public void ALineInsideAPlacedCellIsNotAShort(bool drawnCell)
    {
        const string tech = "pcb";
        LayoutPin[] ends = [Pin("A", -200, 0, 1), Pin("B", 200, 0, 1)];
        Cell("Line", tech, [Rect(1, -200, -20, 200, 20)], ends);
        Cell("Sub", tech, [], ends, Place("Line", "TL1"));
        if (drawnCell) Schematic("Sub", new SchematicEditModel());
        Cell("Outer", tech, [Square(1, 400, 0, 40)], [Pin("A", -200, 0, 1), Pin("B", 200, 0, 1), Pin("C", 400, 0, 1)], Place("Sub", "S1"));
        string clay = Cell("Board", tech, [Rect(1, -500, -20, -190, 20), Rect(1, 190, -20, 300, 20)], [], Place("Sub", "X1"), Place("Outer", "X2"));
        foreach (string part in new[] { "X1", "X2" })
        {
            var nets = Nets(clay, part);
            Assert.NotEqual(nets["A"], nets["B"]);
        }
        Assert.Equal(Nets(clay, "X1")["B"], Nets(clay, "X2")["B"]);   // the trace they both end on
        Assert.Equal(3, Nets(clay, "X2").Values.Distinct().Count());

        // Hierarchical, the cell's own schematic or not.
        var run = LvsRun.Run(LayoutPersistence.LoadFromFile(clay), clay, CellOf(clay), TechPersistence.LoadFromFile(Path.Combine(_root, tech + ".ctech")),
                             new SchematicEditModel { SchematicDirectory = Path.Combine(CellOf(clay), "schematic") }, Path.Combine(CellOf(clay), "schematic", "Board.csch"));
        var x1 = run.Layout.Devices.Single(d => d.Designator == "X1").Terminals.ToDictionary(t => t.Name!, t => t.NetIndex);
        Assert.NotEqual(x1["A"], x1["B"]);

        // The same metal as a ground via's stays, and joins.
        string line = Path.Combine(CellFolder.SubFolderPath(Path.Combine(_root, "Line"), ViewType.Layout), "Line.clay");
        var via = LayoutPersistence.LoadFromFile(line);
        via.PCellOrigin = new CircuitRF.Design.Layout.PCellOrigin("VIAGND", new Dictionary<string, CircuitRF.Design.Layout.PCells.PCellValue>());
        LayoutPersistence.SaveToFile(line, via);
        CellLayoutResolver.InvalidateUnder(_root);
        Assert.Equal(Nets(clay, "X1")["A"], Nets(clay, "X1")["B"]);
    }

    /// <summary>A die is placed with its designator off, a cell of the board's own technology with it on.</summary>
    [Fact]
    public void ADieIsPlacedWithItsDesignatorOff()
    {
        Cell("Resistor", "pcb", [Rect(1, 0, 0, 100, 100)], []);
        string board = Cell("Board", "pcb", [], []);
        var vm = new CircuitRF.Ui.ViewModels.WorkspaceViewModel().GetOrCreateLayoutSession(board);
        Assert.True(vm.CommitDragInstancePlacement("../../Die", 0, 0));
        Assert.True(vm.CommitDragInstancePlacement("../../Resistor", 5_000_000, 0));
        Assert.Equal([false, true], vm.Model.Instances.Select(i => i.DesignatorShown));
    }

    /// <summary>Which land a pin is on is read from the copper: two lands joined join their two pins and no others.</summary>
    [Fact]
    public void ThePinsAreOnTheLandsUnderThem()
    {
        (long X, long Y)[] at = [.. Pads.Select(p => (-p.X, p.Y))];
        // Pads 1 and 2 land at (400, 200) and (-300, 250): a strip through both.
        string clay = Cell("Board", "pcb", [.. Lands(1, at), Rect(1, -300, 215, 400, 235)], [], Place("Die", "D1", mirror: true, faceDown: true));
        var nets = Nets(clay, "D1");
        Assert.Equal(nets["1"], nets["2"]);
        Assert.Equal(3, Pads.Select(p => nets[p.Name]).Distinct().Count());
    }

    /// <summary>Face down on the bottom, it is the right way up under the board: plan as drawn, its pads against the bottom copper.</summary>
    [Fact]
    public void OnTheBottom()
    {
        (long X, long Y)[] at = [.. Pads.Select(p => (p.X, p.Y))];
        string clay = Cell("Board", "pcb", Lands(BottomCopper, at), [], Place("Die", "D1", faceDown: true, bottom: true));
        AssertPads(at.Select(p => ((double)p.X, (double)p.Y)), PadSolids(View3d("Board"), "D1"), -3e-6);
        var nets = Nets(clay, "D1");
        Assert.All(Pads, p => Assert.True(nets[p.Name] >= 0));
        Assert.Equal(4, Pads.Select(p => nets[p.Name]).Distinct().Count());
    }

    /// <summary>Inside a module that is itself face down, turned a quarter: twice over is face up, and the module rests on the die it holds.</summary>
    [Fact]
    public void InAFaceDownModule()
    {
        (long X, long Y)[] at = [.. Pads.Select(p => (1000 - p.X, p.Y))];
        Cell("Module", "pcb", [.. Lands(1, at), Rect(1, -900, -900, -800, -800)], [], Place("Die", "D1", x: 1000, mirror: true, faceDown: true));
        string clay = Cell("Board", "pcb", [Rect(1, -3000, -3000, 3000, 3000)], [], Place("Module", "M1", turn: 90, mirror: true, faceDown: true));
        // Module frame (1000 - x, y); mirrored (x - 1000, y); turned 90 degrees (-y, x - 1000).
        var e = View3d("Board");
        // The die's back is the module's lowest point, on the board: its pads are 100 µm of GaAs and the back metal above that.
        AssertPads(Pads.Select(p => ((double)-p.Y, (double)(p.X - 1000))), PadSolids(e, "M1/D1"), BoardTop + DieHeight - 3e-6);
        var copper = e.Solids.Where(s => s.Name.StartsWith("U1/M1/", StringComparison.Ordinal) && !s.Name.StartsWith("U1/M1/D1/", StringComparison.Ordinal))
                             .Min(s => Em3dProblem.Bounds(s.Primitive).Item3);
        Assert.Equal(BoardTop + DieHeight, copper, 9);
        Assert.Empty(ChipCells.CannotBeMade(LayoutPersistence.LoadFromFile(clay).Instances, Path.GetDirectoryName(clay)!, _pcb, 1000));
    }

    /// <summary>A mirror image standing face up, and a face-down part that is not mirrored, are both said, by name.</summary>
    [Fact]
    public void AnImpossibleMirrorIsSaid()
    {
        string clay = Cell("Board", "pcb", [Rect(1, -3000, -3000, 3000, 3000)], [],
                           Place("Die", "D1", mirror: true), Place("Die", "D2", x: 1500, faceDown: true), Place("Die", "D3", x: -1500));
        var said = ChipCells.CannotBeMade(LayoutPersistence.LoadFromFile(clay).Instances, Path.GetDirectoryName(clay)!, _pcb, 1000);
        Assert.Equal(["D1", "D2"], said.Select(s => s.Split(' ')[0]));
    }

    /// <summary>What is face down is turned over in one step, a die of the layout's own technology becomes a stacked die with it, and the file
    /// says version 2 for as long as it holds one.</summary>
    [Fact]
    public void MountInTheEditor()
    {
        string clay = Cell("Pair", "mmic", [Rect(1, -900, -900, -800, -800)], [], Place("Die", "D1", turn: 30));
        var vm = new LayoutEditorViewModel(LayoutPersistence.LoadFromFile(clay), clay) { Technology = _mmic };
        string before = LayoutPersistence.Serialize(vm.Model);
        Assert.Contains("\"FormatVersion\": 1", before);
        vm.SelectInstance(0);
        vm.SetSelectedInstanceFaceDown(true);
        var d = vm.Model.Instances[0];
        Assert.Equal((true, true, true, 330.0), (d.FaceDown, d.StackedDie, d.MirrorX, d.RotationDegrees));
        string after = LayoutPersistence.Serialize(vm.Model);
        Assert.Contains("\"FormatVersion\": 2", after);
        Assert.True(LayoutPersistence.Deserialize(after).Instances[0].FaceDown);
        vm.UndoCommand.Execute(null);
        Assert.Equal(before, LayoutPersistence.Serialize(vm.Model));
    }

    /// <summary>A die on a die with a gap: the fill reaches from one to the other over the part they share, and nothing is filled without a gap.</summary>
    [Fact]
    public void FillJoinsTwoDies()
    {
        LayoutInstance Upper(long gap) { var u = Place("Die", "S2", x: 200); (u.StandoffDbu, u.GapFill) = (gap, "Underfill"); return u; }
        string clay = Cell("Board", "pcb", [Rect(1, -3000, -3000, 3000, 3000)], [], Place("Die", "S1"), Upper(20_000));
        var e = View3d("Board");
        var fill = e.Solids.Single(s => s.Name == "U1/S2/fill");
        var b = Em3dProblem.Bounds(fill.Primitive);
        double lower = BoardTop + DieHeight;   // S1's pads, 3 µm over its substrate, which the fill reaches between them
        Assert.Equal(lower - 3e-6, b.Item3, 9);
        Assert.Equal(lower + 20e-6, b.Item6, 9);
        Assert.Equal(lower, Hi("S1"), 9);
        Assert.Equal(b.Item6, Lo("S2"), 9);
        Assert.Equal((-300, 500), (Math.Round(b.Item1 * 1e6, 3), Math.Round(b.Item4 * 1e6, 3)));   // only where the two overlap
        Assert.True(fill.Order < e.Solids.Where(s => s.Name.StartsWith("U1/S", StringComparison.Ordinal) && s != fill).Min(s => s.Order));

        var bonds = PackageBonds.WithParts(LayoutPersistence.LoadFromFile(clay), clay, _pcb);
        Assert.Equal((lower + 20e-6, lower + 20e-6 + DieHeight), bonds.HeightOf(bonds.Parts.Parts[1]) is var (lo, hi) ? (lo * 1e-9, hi * 1e-9) : default);

        Cell("Board", "pcb", [Rect(1, -3000, -3000, 3000, 3000)], [], Place("Die", "S1"), Upper(0));
        Assert.DoesNotContain(View3d("Board").Solids, s => s.Name.EndsWith("/fill", StringComparison.Ordinal));

        double Lo(string part) => Math.Round(Of(part).Min(s => Em3dProblem.Bounds(s.Primitive).Item3), 12);
        double Hi(string part) => Math.Round(Of(part).Max(s => Em3dProblem.Bounds(s.Primitive).Item6), 12);
        IEnumerable<Em3dSolid> Of(string part) => e.Solids.Where(s => s != fill && s.Role != Em3dRole.Air && !s.Name.EndsWith("/Air", StringComparison.Ordinal) && s.Name.StartsWith($"U1/{part}/", StringComparison.Ordinal));
    }

    /// <summary>On the canvas a face-down die is fainter than the same die face up, and its edge (the lower one, clear of the designators) is dashed; one inside a placed cell too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DrawnSeeThrough(bool nested)
    {
        LayoutInstance[] two = [Place("Die", "D1", x: -600, mirror: true, faceDown: true), Place("Die", "D2", x: 600)];
        string clay = Cell(nested ? "Module" : "Board", "pcb", [], [], two);
        if (nested) clay = Cell("Board", "pcb", [], [], Place("Module", "M1"));
        using var surface = SKSurface.Create(new SKImageInfo(480, 200));
        LayoutRenderer.Draw(surface.Canvas, LayoutPersistence.LoadFromFile(clay), _pcb, new LayoutViewport(-1_200_000, -500_000, 2e-4, 480, 200),
                            new LayoutRenderOptions { Theme = LayoutRenderTheme.Light, ShowGrid = false, BaseDir = Path.GetDirectoryName(clay)! });
        using var image = surface.Snapshot();
        using var map = SKBitmap.FromImage(image);
        int Ink(long x, long y) => Off(map.GetPixel((int)((x + 1200) * 0.2), (int)(200 - (y + 500) * 0.2)));
        int Off(SKColor c) => Math.Abs(c.Red - map.GetPixel(2, 40).Red) + Math.Abs(c.Green - map.GetPixel(2, 40).Green) + Math.Abs(c.Blue - map.GetPixel(2, 40).Blue);
        Assert.InRange(Ink(-600, 0), 1, Ink(600, 0) - 1);

        int Changes(long x0) => Enumerable.Range((int)((x0 + 1200) * 0.2) + 4, 180).Select(px => Enumerable.Range(158, 5).Max(py => Off(map.GetPixel(px, py))))
                                          .Aggregate((Last: -1, N: 0), (a, ink) => (ink, a.N + (a.Last >= 0 && Math.Abs(ink - a.Last) > 40 ? 1 : 0))).N;
        Assert.True(Changes(-1100) > 10, $"{Changes(-1100)}");
        Assert.True(Changes(100) < 4, $"{Changes(100)}");
    }

    // ── Bumps ──

    // The die again, with bumps of two types drawn on its pads: 'high' on the first three, 'low' on the last.
    private void Bumped(string cell, TechBump high, TechBump low, int half)
    {
        _mmic.Bumps.Clear();
        foreach (var (b, layer) in new[] { (high, 40), (low, 41) })
        {
            (b.Layer, b.On, b.Name) = (new LayerKey(layer, 0), "Metal1", $"{b.Name} {layer}");
            if (_mmic.Layers.All(l => l.Key != b.Layer)) _mmic.Layers.Add(new LayerDef { Key = b.Layer, Name = $"Bump {layer}" });
            _mmic.Bumps.Add(b);
        }
        _mmic.MaterialLibraries = null;
        foreach (string m in new[] { "Copper", "Solder (generic lead-free)" })
            if (_mmic.FindMaterial(m) is null) _mmic.Materials.Add(MaterialLibraries.LoadGeneric().Single(x => x.Name == m));
        Assert.DoesNotContain(TechValidation.Analyze(_mmic), p => p.Id == TechValidation.Ids.BumpInvalid);
        TechPersistence.SaveToFile(Path.Combine(_root, "mmic.ctech"), _mmic);
        Cell(cell, "mmic", [.. Pads.Select(p => Square(1, p.X, p.Y, 40)), Rect(30, -500, -300, 500, 300),
                            .. Pads.Select((p, i) => Square(i < 3 ? 40 : 41, p.X, p.Y, half))],
             [.. Pads.Select(p => Pin(p.Name, p.X, p.Y, 1)), Pin("B", 0, 0, 30)]);
    }

    private static TechBump Landed() { var b = Pillar(60, cap: 20); b.LandDbu = 60_000; return b; }

    private static TechBump Pillar(long um, long? cap = null)
        => new() { Name = $"P{um}", DiameterDbu = 50_000, HeightDbu = um * 1000, Material = "Copper", CapMaterial = cap is null ? null : "Solder (generic lead-free)", CapHeightDbu = cap * 1000 };

    /// <summary>The part rests on its tallest bumps; a shorter one is short by the difference and not joined, and its solid says the same.</summary>
    [Fact]
    public void TwoHeightsOfBump()
    {
        Bumped("Die", Pillar(60, cap: 20), Pillar(45), 25);
        string clay = Cell("Board", "pcb", Lands(1, [.. Pads.Select(p => (-p.X, p.Y))]), [], Place("Die", "D1", mirror: true, faceDown: true));
        var part = Assert.Single(PackageBonds.WithParts(LayoutPersistence.LoadFromFile(clay), clay, _pcb).Parts.Parts);
        Assert.Equal(BoardTop + 60e-6, part.RestsNm * 1e-9, 9);
        Assert.Equal([BumpEnd.Joined, BumpEnd.Joined, BumpEnd.Joined, BumpEnd.Short], part.Joints.Select(j => j.End));
        Assert.Equal(15_000, part.Joints[3].GapNm);
        Assert.Equal("D1/bump/4 at 100, -250 µm is 15 µm short of the metal under it.", part.Joints[3].Problem(1000));

        var e = View3d("Board");
        AssertPads(Pads.Select(p => ((double)-p.X, (double)p.Y)), PadSolids(e, "D1"), BoardTop + 60e-6);
        (double, double) Z(string name) => Em3dProblem.Bounds(e.Solids.Single(s => s.Name == "U1/D1/" + name).Primitive) is var b ? (Math.Round(b.Item3, 10), Math.Round(b.Item6, 10)) : default;
        Assert.Equal((Math.Round(BoardTop + 20e-6, 10), Math.Round(BoardTop + 60e-6, 10)), Z("bump/1"));
        Assert.Equal((Math.Round(BoardTop, 10), Math.Round(BoardTop + 20e-6, 10)), Z("bump/1/cap"));
        Assert.Equal((Math.Round(BoardTop + 15e-6, 10), Math.Round(BoardTop + 60e-6, 10)), Z("bump/4"));
    }

    /// <summary>A 100 µm ball between two 80 µm pads is 69 µm high and 106 µm across, and holds the solder it had.</summary>
    [Fact]
    public void ABallKeepsItsSolder()
    {
        Assert.Equal(69, Bumps.BallHeight(100, 80, 80), 0.5);
        var ball = CircuitRF.Design.ThreeD.C3dFacetedSphere.Flattened(new Point3(0, 0, 0), 80, 80, Bumps.BallHeight(100, 80, 80), 16);
        Assert.Equal(53, ball.Vertices.Max(v => Math.Sqrt(v.X * v.X + v.Y * v.Y)) / Math.Sqrt(2 * Math.PI / 16 / Math.Sin(2 * Math.PI / 16)), 0.5);
        Assert.Equal(1, ball.SignedVolume() / (Math.PI / 6 * 1e6), 0.03);
    }

    /// <summary>Only bumps join a bumped die to the board. Pads 1 and 5 are one net of the die, 5 with no pin: its bump moved onto another land
    /// joins that land's net to it, and a pad whose bump is short is open.</summary>
    [Fact]
    public void LvsReadsTheBumps()
    {
        Bumped("Die", Pillar(60), Pillar(45), 25);
        string die = Path.Combine(_root, "Die", "layout", "Die.clay");
        var view = LayoutPersistence.LoadFromFile(die);
        view.Shapes.AddRange([Square(1, -400, -200, 40), Rect(1, -405, -200, -395, 200), Square(40, -400, -200, 25)]);
        LayoutPersistence.SaveToFile(die, view);
        CellLayoutResolver.InvalidateUnder(_root);

        // Each land under its pad, and the fifth's own land moved over pad 1's or left where it lands on 2's.
        string clay = Cell("Board", "pcb", Lands(1, (400, 200), (-300, 250), (-350, -200), (100, -250), (400, -200)), [], Place("Die", "D1", mirror: true, faceDown: true));
        var nets = Nets(clay, "D1");
        Assert.Equal(4, Pads.Select(p => nets[p.Name]).Distinct().Count());

        // Now bump 5 sits on copper that is pad 2's net: the die ties the two together.
        clay = Cell("Board", "pcb", [.. Lands(1, (400, 200), (-300, 250), (-350, -200), (100, -250), (400, -200)), Rect(1, -300, 270, 500, 290), Rect(1, 480, -200, 500, 290), Rect(1, 400, -210, 500, -190)],
                    [], Place("Die", "D1", mirror: true, faceDown: true));
        nets = Nets(clay, "D1");
        Assert.Equal(nets["1"], nets["2"]);
        Assert.NotEqual(nets["1"], nets["3"]);
        Assert.Contains(Notes(clay), n => n.Contains("at 100, -250 µm is 15 µm short", StringComparison.Ordinal));
    }

    /// <summary>With no BUMP in the schematic its bumps are ideal and LVS says so once. A BUMP on a pin makes that pin's bumps devices, two on one
    /// net matched by one of N = 2, and leaves the rest ideal.</summary>
    [Fact]
    public void ABumpOfTheSchematicIsADevice()
    {
        Bumped("Die", Pillar(60, cap: 20), Pillar(60, cap: 20), 25);
        string die = Path.Combine(_root, "Die", "layout", "Die.clay");
        var view = LayoutPersistence.LoadFromFile(die);
        view.Shapes.AddRange([Square(1, -400, -200, 40), Rect(1, -405, -200, -395, 200), Square(40, -400, -200, 25)]);   // pad 1's second bump
        LayoutPersistence.SaveToFile(die, view);
        CellLayoutResolver.InvalidateUnder(_root);
        string clay = Cell("Board", "pcb", [.. Lands(1, (400, 200), (-300, 250), (-350, -200), (100, -250), (400, -200)), Rect(1, 395, -200, 405, 200)], [],
                           Place("Die", "D1", mirror: true, faceDown: true));

        var inside = new SchematicEditModel();
        for (int port = 1; port <= 5; port++)
        {
            var pin = new EditableComponent { InstanceName = $"P{port}", Symbol = SymbolKind.Pin, X = 400 * port, Y = 0 };
            pin.Parameters.Add(new EditableParameter { Name = "Num", Expression = $"{port}" });
            inside.Components.Add(pin);
        }
        Schematic("Die", inside);
        var bare = Run();
        Assert.Contains(bare, n => n.StartsWith("D1: 5 bump(s) read as ideal", StringComparison.Ordinal));
        Assert.Equal([], bare.Where(n => n.StartsWith("error", StringComparison.Ordinal)));

        var modelled = Run((1, "2"), (3, "1"));
        Assert.Contains(modelled, n => n.StartsWith("D1: 2 bump(s) read as ideal", StringComparison.Ordinal));
        Assert.Equal([], modelled.Where(n => n.StartsWith("error", StringComparison.Ordinal)));

        Assert.Contains(Run((1, "3")), n => n.Contains("error", StringComparison.OrdinalIgnoreCase) && n.Contains('N'));

        List<string> Run(params (int Pin, string N)[] bumps)
        {
            var model = new SchematicEditModel { SchematicDirectory = Path.Combine(CellOf(clay), "schematic") };
            Directory.CreateDirectory(model.SchematicDirectory);
            model.Components.Add(new EditableComponent { InstanceName = "D1", CellRef = "../../Die", Symbol = SymbolKind.Generic });
            foreach (var (pin, n) in bumps)
            {
                var bump = new EditableComponent { InstanceName = $"BP{pin}", Symbol = SymbolKind.Bump, X = 400 * (pin - 1) - 200, Y = 200 };
                bump.Parameters.Add(new EditableParameter { Name = "Type", Expression = "P60 40" });
                bump.Parameters.Add(new EditableParameter { Name = "N", Expression = n });
                model.Components.Add(bump);
            }
            var run = LvsRun.Run(LayoutPersistence.LoadFromFile(clay), clay, CellOf(clay), _pcb, model, Path.Combine(model.SchematicDirectory, "Board.csch"));
            return [.. run.Findings.Select(f => f.Severity is CircuitRF.Diagnostics.DiagnosticSeverity.Error ? "error: " + f.Diagnostic.Render() : f.Diagnostic.Render())];
        }
    }

    /// <summary>A BUMPS under a die: Update Schematic fills its map in the die's own frame, so moving or turning the die leaves it as it was and moving a
    /// bump does not; LVS reads it as a BUMP on each net, and refuses two nets exchanged.</summary>
    [Fact]
    public void ABumpsFollowsTheDie()
    {
        Bumped("Die", Pillar(60, cap: 20), Pillar(60, cap: 20), 25);
        string clay = Cell("Board", "pcb", Lands(1, [.. Pads.Select(p => (-p.X, p.Y))]), [], Place("Die", "D1", mirror: true, faceDown: true));
        var inside = new SchematicEditModel();
        for (int port = 1; port <= 5; port++)
        {
            var pin = new EditableComponent { InstanceName = $"P{port}", Symbol = SymbolKind.Pin, X = 400 * port };
            pin.Parameters.Add(new EditableParameter { Name = "Num", Expression = $"{port}" });
            inside.Components.Add(pin);
        }
        Schematic("Die", inside);
        var model = new SchematicEditModel();
        var bumps = new EditableComponent { InstanceName = "BS1", Symbol = SymbolKind.Bumps, X = 0, Y = 1000 };
        foreach (var p in ComponentTypeRegistry.DefaultParameters(SymbolKind.Bumps, 4)) bumps.Parameters.Add(new EditableParameter { Name = p.Name, Expression = p.Expression, Unit = p.Unit });
        model.Components.Add(bumps);
        Schematic("Board", model);

        string csch = SchematicFromLayout.Run(clay).SchematicPath;
        EditableComponent Filled() => SchematicPersistence.LoadFromFile(csch).Item1.Components.Single(c => c.Symbol == SymbolKind.Bumps);
        string Value(string name) => Filled().Parameters.Single(p => p.Name == name).Expression;
        const string map = "1:-400,200;2:300,250;3:350,-200;4:-100,-250";
        Assert.Equal((map, "X1", "P60 40"), (Value("Map"), Value("Part"), Value("Type")));
        Assert.Equal(["1", "1.board", "2", "2.board", "3", "3.board", "4", "4.board"], SymbolPortDefs.For(Filled()).Select(p => p.Name));
        string dir = Path.GetDirectoryName(csch)!;
        Assert.Null(MountedBumps.Unsynced(Filled(), dir));

        // Another place and another way round, on lands that follow it.
        Cell("Board", "pcb", Lands(1, [.. Pads.Select(p => (p.X + 1000, -p.Y))]), [], Place("Die", "X1", x: 1000, turn: 180, mirror: true, faceDown: true));
        Assert.Null(MountedBumps.Unsynced(Filled(), dir));
        string die = Path.Combine(_root, "Die", "layout", "Die.clay");
        var view = LayoutPersistence.LoadFromFile(die);
        var moved = view.Shapes.OfType<RectShape>().First(r => r.Layer.Layer == 40);
        (moved.X1, moved.X2) = (moved.X1 + 5000, moved.X2 + 5000);
        LayoutPersistence.SaveToFile(die, view);
        CellLayoutResolver.InvalidateUnder(_root);
        Assert.StartsWith("BS1: the layout's bumps under X1 are not these (Map)", MountedBumps.Unsynced(Filled(), dir), StringComparison.Ordinal);

        // Its pins on the die's, then with two exchanged.
        List<string> Errors(params int[] order)
        {
            var wired = SchematicPersistence.LoadFromFile(csch).Item1;
            wired.SchematicDirectory = dir;
            var part = wired.Components.Single(c => c.Symbol == SymbolKind.Bumps);
            var die1 = wired.Components.Single(c => c.InstanceName == "X1");
            var pins = SymbolPortDefs.For(part);
            for (int k = 0; k < 4; k++)
            {
                var wire = new EditableWire();
                wire.Points.AddRange([(die1.X + 400 * k - 200, die1.Y), (part.X + pins[2 * order[k]].LocalX, part.Y + pins[2 * order[k]].LocalY)]);
                wired.Wires.Add(wire);
            }
            var run = LvsRun.Run(LayoutPersistence.LoadFromFile(clay), clay, CellOf(clay), _pcb, wired, csch);
            return [.. run.Findings.Where(f => f.Severity is CircuitRF.Diagnostics.DiagnosticSeverity.Error).Select(f => f.Diagnostic.Render())];
        }
        Assert.Equal([], Errors(0, 1, 2, 3));
        Assert.NotEmpty(Errors(1, 0, 2, 3));
    }

    /// <summary>A bump map read into a die, whichever columns it has, and written again is the same map; a net that is no pin and a bump on another
    /// net's metal are named.</summary>
    [Fact]
    public void ABumpMapComesBack()
    {
        Bumped("Die", Pillar(60, cap: 20), Pillar(45), 25);
        string die = Cell("Bare", "mmic", [.. Pads.Select(p => Square(1, p.X, p.Y, 40))], [.. Pads.Select(p => Pin(p.Name, p.X, p.Y, 1))]);
        var view = LayoutPersistence.LoadFromFile(die);
        const string table = "Signal;Ball;Pos X (mm);Pos Y (mm)\n1;A1;-0.4;0.2\n2;A2;0.3;0.25\n3;B1;0.35;-0.2\nRF9;B2;-0.1;-0.25\n";
        var read = BumpTable.Read(table, null, out _)!;
        Assert.Equal("name from \"Ball\", x from \"Pos X (mm)\", y from \"Pos Y (mm)\", net from \"Signal\"", read.Columns);
        var drawn = read.Draw(view, die, _mmic, _mmic.Bumps[0]);
        Assert.Equal((4, "RF9 matches no pin (1 bump)."), (drawn.Shapes.Count, Assert.Single(drawn.Said)));

        string written = BumpTable.Write(BumpTable.Of(view, die, _mmic));
        Assert.Equal("name,x_um,y_um,net\nA1,-400,200,1\nA2,300,250,2\nB1,350,-200,3\nB2,-100,-250,4\n", written);
        var again = BumpTable.Read(written, null, out _)!;
        Assert.Equal((0, 4), (again.Draw(view, die, _mmic, _mmic.Bumps[0]).Shapes.Count, again.Rows.Count));
        Assert.Equal(written, BumpTable.Write(again.Rows));

        Assert.Null(BumpTable.Read("name,x,y,net\nA1,-400,200,1\n", null, out string? why));
        Assert.Contains("unit", why, StringComparison.Ordinal);
    }

    /// <summary>A bump belongs to the pad it touches when its middle is past the pad's edge, over the back plane: drawn as a circle or as a
    /// polygon, in the exported map and in the one a BUMPS is filled with.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ABumpPastItsPadsEdgeKeepsItsNet(bool polygon)
    {
        Bumped("Die", Pillar(60, cap: 20), Pillar(60, cap: 20), 25);
        string die = Path.Combine(_root, "Die", "layout", "Die.clay");
        var view = LayoutPersistence.LoadFromFile(die);
        foreach (var pad in view.Shapes.OfType<RectShape>().Where(r => r.Layer.Layer == 1)) pad.X2 = (pad.X1 + pad.X2) / 2 - 5000;
        foreach (var pin in view.Pins.Where(p => p.Layer.Layer == 1)) pin.X -= 20_000;
        if (polygon)
            foreach (var c in view.Shapes.OfType<CircleShape>().ToList())
                view.Shapes[view.Shapes.IndexOf(c)] = new PolygonShape { Layer = c.Layer, Xy = LayoutFlattener.Flatten(c, 5)[0] };
        LayoutPersistence.SaveToFile(die, view);
        CellLayoutResolver.InvalidateUnder(_root);

        Assert.Equal(["1", "2", "3", "4"], BumpTable.Of(view, die, _mmic).Select(b => b.Net).Order());
        string clay = Cell("Board", "pcb", Lands(1, [.. Pads.Select(p => (-p.X, p.Y))]), [], Place("Die", "D1", mirror: true, faceDown: true));
        var under = Assert.Single(MountedBumps.Of(LayoutPersistence.LoadFromFile(clay), clay, _pcb));
        Assert.Equal(["1", "2", "3", "4"], under.Map.Bumps.Select(b => b.Net));

        // The same bumps drawn on the board instead.
        view.Shapes.RemoveAll(s => s.Layer.Layer is 40 or 41);
        LayoutPersistence.SaveToFile(die, view);
        CellLayoutResolver.InvalidateUnder(_root);
        var type = Pillar(60);
        (type.Layer, type.On) = (new LayerKey(40, 0), InsideParts.Bands(_pcb).Last(b => b.Layer.Kind == StackupKind.Conductor).Layer.Name);
        _pcb.Bumps.Add(type);
        clay = Cell("Pillared", "pcb", [.. Lands(1, [.. Pads.Select(p => (-p.X, p.Y))]), .. Pads.Select(p => new CircleShape { Layer = type.Layer, Cx = -p.X * 1000, Cy = p.Y * 1000, R = 25_000 })],
                    [], Place("Die", "D1", mirror: true, faceDown: true));
        under = Assert.Single(MountedBumps.Of(LayoutPersistence.LoadFromFile(clay), clay, _pcb));
        Assert.Equal(["1", "2", "3", "4"], under.Map.Bumps.Select(b => b.Net));
    }

    private void Schematic(string cell, SchematicEditModel model)
    {
        string dir = CellFolder.SubFolderPath(Path.Combine(_root, cell), ViewType.Schematic);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, cell + ".csch"), SchematicPersistence.Serialize(model));
    }

    /// <summary>A placed grid of BUMPs, three over each of two pads: six solids in 3D, a BUMP of N = 3 for each net from Update Schematic, and
    /// Update Layout re-counts a grid that is all one component's.</summary>
    [Fact]
    public void AnArrayOfBumps()
    {
        Bumped("Die", Pillar(60, cap: 20), Pillar(60, cap: 20), 25);
        string clay = Cell("Grid", "mmic", [Rect(1, -200, -50, 200, 50), Rect(1, -200, 150, 200, 250)], [Pin("1", 0, 0, 1), Pin("2", 0, 200, 1)]);
        string baseDir = Path.GetDirectoryName(clay)!;
        var words = new Dictionary<string, PCellValue> { ["Type"] = PCellValue.Text("P60 40"), ["Diameter"] = 50e-6 };
        string made = GeneratedCellStore.GetOrCreate(_root, "BUMP", words, _mmic, null, PCellLayerSelection.Default);
        var view = LayoutPersistence.LoadFromFile(clay);
        view.Instances.Add(new LayoutInstance { CellRef = Path.GetRelativePath(baseDir, made).Replace('\\', '/'), Mag = 1, X = -100_000, Rows = 2, Cols = 3, PitchX = 100_000, PitchY = 200_000 });
        LayoutPersistence.SaveToFile(clay, view);
        CellLayoutResolver.InvalidateUnder(_root);

        // Three across and two up, where the grid puts them.
        var at = View3d("Grid").Solids.Where(s => System.Text.RegularExpressions.Regex.IsMatch(s.Name, @"^U1/bump/\d+$")).Select(s => Em3dProblem.Bounds(s.Primitive))
            .Select(b => ((int)Math.Round((b.Item1 + b.Item4) * 5e5), (int)Math.Round((b.Item2 + b.Item5) * 5e5))).Order().ToList();
        Assert.Equal([(-100, 0), (-100, 200), (0, 0), (0, 200), (100, 0), (100, 200)], at);

        Assert.Equal(["3", "3"], Counts(SchematicFromLayout.Run(clay).SchematicPath));

        // On one net, the grid is one component and follows its N.
        view.Shapes.Add(Rect(1, -10, 50, 10, 150));
        LayoutPersistence.SaveToFile(clay, view);
        string csch = Path.Combine(CellOf(clay), "schematic", "Grid.csch");
        File.Delete(csch);
        Assert.Equal(csch, SchematicFromLayout.Run(clay).SchematicPath);
        Assert.Equal(["6"], Counts(csch));
        var (model, _, _) = SchematicPersistence.LoadFromFile(csch);
        model.Components.Single(c => c.Symbol == SymbolKind.Bump).Parameters.Single(p => p.Name == "N").Expression = "8";
        File.WriteAllText(csch, SchematicPersistence.Serialize(model));
        Assert.Null(LayoutFromSchematic.Run(csch).Refusal);
        var grid = LayoutPersistence.LoadFromFile(clay).Instances.Single();
        Assert.Equal((2, 4), (grid.Rows, grid.Cols));

        static List<string> Counts(string csch) => [.. SchematicPersistence.LoadFromFile(csch).Item1.Components.Where(c => c.Symbol == SymbolKind.Bump)
            .Select(c => c.Parameters.Single(p => p.Name == "N").Expression)];
    }

    /// <summary>The beginner's path: a bare die on bare board, its bumps added by type, its lands drawn by the placement in copper and mask, seen
    /// by the flatten every consumer reads, moving with it, and gone at None. A pad the bump does not fit is named and left alone.</summary>
    [Fact]
    public void LandsBelongToThePlacement()
    {
        string die = Path.Combine(_root, "Die", "layout", "Die.clay");
        var view = LayoutPersistence.LoadFromFile(die);
        view.Shapes.Add(Square(1, 400, 0, 20));
        view.Pins.Add(Pin("Small", 400, 0, 1));
        var metal = BumpPlacer.MetalOf(view, die, _mmic)!;
        var type = BumpTypes.Install(_mmic, "Cu pillar 75", metal: metal)!;
        var pads = BumpPlacer.PadsOf(view, die, _mmic, metal, type.DiameterDbu);
        Assert.Equal([.. Pads.Select(p => (p.X * 1000, p.Y * 1000, true)), (400_000, 0, false)], pads.Select(p => (p.X, p.Y, p.Fits)));
        view.Shapes.AddRange(BumpPlacer.Shapes(pads, type, 1000));
        Assert.Equal(["Small"], BumpPlacer.PadsOf(view, die, _mmic, metal, type.DiameterDbu).Select(p => p.Name));
        LayoutPersistence.SaveToFile(die, view);
        TechPersistence.SaveToFile(Path.Combine(_root, "mmic.ctech"), _mmic);
        CellLayoutResolver.InvalidateUnder(_root);

        string clay = Cell("Board", "pcb", [], [], Place("Die", "D1", x: 1000, mirror: true, faceDown: true));
        var board = LayoutPersistence.LoadFromFile(clay);
        var roles = SurfaceRoles.For(_pcb).Top;
        Assert.Equal(Pads.Select(p => (1000 - p.X, p.Y, 45L)).Order(), LandsOn(roles.Copper));
        Assert.Equal(LandsOn(roles.Copper), LandsOn(roles.Soldermask));
        Assert.All(PackageBonds.WithParts(board, clay, _pcb).Parts.Parts.Single().Joints, j => Assert.Equal(BumpEnd.Joined, j.End));

        board.Instances[0].Side = PlacementSide.Bottom;
        Assert.Empty(LandsOn(roles.Copper));
        Assert.Equal(4, LandsOn(SurfaceRoles.For(_pcb).Bottom.Copper).Count);
        board.Instances[0].Lands = PartLands.None;
        Assert.Empty(LandsOn(SurfaceRoles.For(_pcb).Bottom.Copper));

        List<(long, long, long)> LandsOn(LayerKey? layer) => [.. LayoutDesignFlatten.Flatten(board, CellOf(clay), _pcb, null, null).Shapes.OfType<CircleShape>()
            .Where(c => c.Layer == layer).Select(c => ((c.Cx + 500) / 1000, (long)Math.Round(c.Cy / 1000.0), c.R / 1000)).Order()];
    }

    /// <summary>A die under a coat with an opening layer. Its pads: the opened metal, a BONDPAD left closed, a placed cell with one pin on its metal's edge, and the die's own
    /// pin; not a cell with two pins, nor a one-pin cell with a via through the substrate. Each is where a wire's foot sticks, by name, and a bump on one with no opening is said
    /// in the dialog, and by LVS and check.</summary>
    [Fact]
    public void WhatIsAPad()
    {
        var open = new LayerKey(60, 0);
        int top = _mmic.Stackup.Layers.First(l => l.Kind == StackupKind.Conductor).DrawingLayers[0].Layer;
        _mmic.Layers.Add(new LayerDef { Key = open, Name = "PAD_OPEN" });
        _mmic.Stackup.Layers.Insert(0, new StackupLayer { Kind = StackupKind.Dielectric, Name = "Coat", Epsr = 7, ThicknessDbu = 1000, OpenWithLayer = "PAD_OPEN" });
        var type = BumpTypes.Install(_mmic, "Cu pillar 75", metal: _mmic.Stackup.Layers.First(l => l.Kind == StackupKind.Conductor))!;
        TechPersistence.SaveToFile(Path.Combine(_root, "mmic.ctech"), _mmic);
        int back = _mmic.Stackup.Layers.Where(l => l.Kind == StackupKind.Via).MaxBy(l => l.SpanToLayer == _mmic.Stackup.Layers.Last(c => c.Kind == StackupKind.Conductor).Name)!.DrawingLayers[0].Layer;
        Cell("PadCell", "mmic", [Square(top, 0, 0, 45)], [Pin("p", -45, 0, top)]);
        Cell("CapCell", "mmic", [Square(top, 0, 0, 45)], [Pin("a", -45, 0, top), Pin("b", 45, 0, top)]);
        Cell("ViaCell", "mmic", [Square(top, 0, 0, 45), Square(back, 0, 0, 20)], [Pin("p", 0, 0, top)]);
        string closed = GeneratedCellStore.GetOrCreate(_root, "BONDPAD", new Dictionary<string, PCellValue> { ["W"] = 90e-6, ["L"] = 90e-6, ["Opening"] = PCellValue.Text("No") },
                                                       _mmic, null, PCellLayerSelection.Default, out _);
        string die = Cell("Padded", "mmic", [Square(top, 0, 300, 45), Square(60, 0, 300, 20), Square(top, 300, 0, 45), Square(top, 0, -300, 45), Rect(30, -500, -400, 500, 400)], [Pin("OUT", 300, 0, top)],
                          Place("PadCell", "P1", -300), Place("CapCell", "C1", -300, 200), Place("ViaCell", "V1", -300, -200));
        var view = LayoutPersistence.LoadFromFile(die);
        view.Instances.Add(new LayoutInstance { CellRef = Path.GetRelativePath(Path.GetDirectoryName(die)!, closed), RefDes = "BP1", X = 300_000, Y = 300_000, Mag = 1 });

        var pads = BumpPlacer.PadsOf(view, die, _mmic, BumpPlacer.MetalOf(view, die, _mmic), type.DiameterDbu);
        Assert.Equal([("0, 300 µm", 0, 300_000, null), ("P1", -300_000, 0, "Coat"), ("BP1", 300_000, 300_000, "Coat"), ("OUT", 300_000, 0, "Coat")],
                     pads.Select(p => (p.Name, p.X, p.Y, p.Coat)));
        Assert.Equal("4 bumps. No opening in Coat: P1, BP1, OUT.", AddBumpsPlan.Summary(pads));

        // Pad Impedance reads the opened one as a pad too, with nothing else to say it is.
        var opened = PadImpedanceProbe.PadAt(view, die, CellOf(die), _mmic, null, 0, 300_000, null);
        Assert.Equal(90_000L * 90_000, Clipper2Lib.Clipper.Area(opened!.Outline));

        view.Shapes.AddRange(BumpPlacer.Shapes(pads, type, 1000));
        LayoutPersistence.SaveToFile(die, view);
        CellLayoutResolver.InvalidateUnder(_root);
        string clay = Cell("Board", "pcb", [], [], Place("Padded", "D1", 1000, mirror: true, faceDown: true));
        Assert.Equal(["D1/BP1", "D1/P1", "D1:0,300", "D1:OUT"],
                     BondPads.Of(LayoutPersistence.LoadFromFile(clay).Instances, Path.GetDirectoryName(clay)!, _pcb).Select(p => p.Path).Order(StringComparer.Ordinal));
        Assert.Contains("D1: 3 bumps go through Coat, with no opening there: bump/2, bump/3, bump/4.", Notes(clay));
        Assert.Contains("3 bumps go through Coat, with no opening there: bump/2, bump/3, bump/4.",
                        LayoutRead.Read(view, die, CellOf(die), _mmic).Notes.Select(n => n.Render()));
    }

    /// <summary>A bump goes through whatever covers the metal it ends on, the die's or the board's: joined, in 3D too, with a warning.</summary>
    [Theory]
    [InlineData(true)]    // the die's bumps on the board's covered lands
    [InlineData(false)]   // bumps drawn in the board under the die's covered pads
    public void ABumpGoesThroughACoat(bool ofDie)
    {
        var tech = ofDie ? _pcb : _mmic;
        var metal = tech.Stackup.Layers.First(l => l.Kind == StackupKind.Conductor);
        tech.Layers.Add(new LayerDef { Key = new LayerKey(60, 0), Name = "PAD_OPEN" });
        tech.Stackup.Layers.Insert(tech.Stackup.Layers.IndexOf(metal), new StackupLayer { Kind = StackupKind.Dielectric, Name = "Coat", Epsr = 4, ThicknessDbu = 10_000, OpenWithLayer = "PAD_OPEN" });
        var type = BumpTypes.Install(ofDie ? _mmic : _pcb, "Cu pillar 75", metal: (ofDie ? _mmic : _pcb).Stackup.Layers.First(l => l.Kind == StackupKind.Conductor))!;
        TechPersistence.SaveToFile(Path.Combine(_root, "pcb.ctech"), _pcb);
        TechPersistence.SaveToFile(Path.Combine(_root, "mmic.ctech"), _mmic);
        int top = _mmic.Stackup.Layers.First(l => l.Kind == StackupKind.Conductor).DrawingLayers[0].Layer, land = _pcb.Stackup.Layers.First(l => l.Kind == StackupKind.Conductor).DrawingLayers[0].Layer;
        LayoutShape[] pads = [Square(top, -200, 0, 45), Square(top, 200, 0, 45), Rect(30, -400, -300, 400, 300)], lands = [Square(land, -200, 0, 45), Square(land, 200, 0, 45)];
        LayoutShape Bump(int x) => new CircleShape { Layer = type.Layer, Cx = x * 1000, Cy = 0, R = type.DiameterDbu / 2 };
        // One of the two is opened: only the other gets the warning.
        LayoutShape[] more = [Bump(-200), Bump(200)], open = [Square(60, 200, 0, 30)];
        Cell("Coated", "mmic", ofDie ? [.. pads, .. more] : [.. pads, .. open], []);
        string clay = Cell("Board", "pcb", ofDie ? [.. lands, .. open] : [.. lands, .. more], [], Place("Coated", "D1", mirror: ofDie, faceDown: true));
        var part = Assert.Single(PackageBonds.WithParts(LayoutPersistence.LoadFromFile(clay), clay, _pcb).Parts.Parts);
        Assert.All(part.Joints, j => Assert.Equal(BumpEnd.Joined, j.End));
        Assert.Single(Notes(clay), n => n.Contains(ofDie ? "1 bump goes through Coat, with no opening there" : "1 bump goes through Coat of D1, with no opening there"));

        var e = View3d("Board");
        Assert.Contains(e.Warnings, w => w.Contains("goes through Coat"));
        (double Low, double High) Z(Em3dSolid s) => Em3dProblem.Bounds(s.Primitive) is var b ? (b.Item3, b.Item6) : default;
        var solids = e.Solids.Where(s => s.Name.Contains("bump/")).Select(Z).ToList();
        var coat = Z(e.Solids.First(s => s.Name.Contains("Coat")));
        // Metal to metal on both, past the coat's outer face.
        Assert.Equal(solids.Min(z => z.Low), BoardTop, 9);
        Assert.Equal(2, solids.Count(z => Math.Abs(z.Low - BoardTop) < 1e-9));
        Assert.Equal(2, solids.Count(z => Math.Abs(z.High - solids.Max(q => q.High)) < 1e-9));
        Assert.True(ofDie ? solids.Min(z => z.Low) < coat.High - 9e-6 : solids.Max(z => z.High) > coat.Low + 9e-6);
    }

    /// <summary>A bare die placed on a bare board, set face down, then Add Bumps: nothing else, and LVS, 3D and Gerber are whole. Drawn in the
    /// board instead, for a die that is not to be changed, the same joints; and the lands become shapes in one step.</summary>
    [Fact]
    public void TheBeginnersPath()
    {
        string board = Cell("Board", "pcb", [], [], Place("Die", "D1", x: 1000)), die = Path.Combine(_root, "Die", "layout", "Die.clay");
        var pins = new SchematicEditModel();
        for (int port = 1; port <= 5; port++)   // four pads and the back
        {
            var pin = new EditableComponent { InstanceName = $"P{port}", Symbol = SymbolKind.Pin, X = 400 * port };
            pin.Parameters.Add(new EditableParameter { Name = "Num", Expression = $"{port}" });
            pins.Components.Add(pin);
        }
        Schematic("Die", pins);
        var model = new SchematicEditModel { SchematicDirectory = Path.Combine(CellOf(board), "schematic") };
        model.Components.Add(new EditableComponent { InstanceName = "D1", CellRef = "../../Die", Symbol = SymbolKind.Generic });
        Schematic("Board", model);
        var shell = new CircuitRF.Ui.ViewModels.WorkspaceViewModel();
        var vm = shell.GetOrCreateLayoutSession(board);
        vm.SelectInstance(0);
        vm.SetSelectedInstanceFaceDown(true);
        Assert.True(vm.CanAddBumps(0));

        // In the board's own layout: its technology's type, a land drawn under each.
        var plan = shell.PlanBumps(vm, vm.Model.Instances[0])!;
        Assert.Equal(2, plan.Homes.Count(h => h.Refusal is null));
        Add(plan, 1);
        Assert.Equal(12, vm.Model.Shapes.Count);
        AssertJoined();
        Assert.Empty(Left(0));
        Assert.Empty(Left(1));
        vm.UndoRedo.Undo();
        Assert.Empty(vm.Model.Shapes);

        // In the die.
        plan = shell.PlanBumps(vm, vm.Model.Instances[0])!;
        vm.UndoRedo.MarkSaved();
        Add(plan, 0);
        Assert.Empty(Left(0));
        Assert.Empty(vm.Model.Shapes);
        AssertJoined();

        // Undone and redone from the board, also after the die has been edited; the board is not changed by it.
        int Bumps() => shell.GetOrCreateLayoutSession(die).Model.Shapes.OfType<CircleShape>().Count();
        int drawn = Bumps();
        vm.UndoLast();
        Assert.Equal((drawn - 4, 4, false), (Bumps(), Left(0).Count, vm.UndoRedo.IsModified));
        vm.RedoLast();
        Assert.Equal((drawn, false), (Bumps(), vm.UndoRedo.IsModified));
        shell.GetOrCreateLayoutSession(die).AddShapes([Rect(1, 5000, 5000, 5010, 5010)], "Edit");
        vm.UndoLast();
        Assert.Equal(drawn - 4, Bumps());
        vm.RedoLast();
        Assert.Equal(drawn, Bumps());
        AssertJoined();

        // One taken away again is the only one offered, and may be drawn under the die instead.
        var inDie = shell.GetOrCreateLayoutSession(die);
        inDie.Model.Shapes.Remove(inDie.Model.Shapes.OfType<CircleShape>().Last());
        CellLayoutResolver.SetLive(die, inDie.Model);
        Assert.Single(Left(0));
        plan = shell.PlanBumps(vm, vm.Model.Instances[0])!;
        Add(plan, 1);
        AssertJoined();
        vm.UndoRedo.Undo();
        plan = shell.PlanBumps(vm, vm.Model.Instances[0])!;
        Add(plan, 0);
        AssertJoined();
        LayoutPersistence.SaveToFile(die, shell.GetOrCreateLayoutSession(die).Model);
        LayoutPersistence.SaveToFile(board, vm.Model);

        var run = LvsRun.Run(vm.Model, board, CellOf(board), _pcb, model, Path.Combine(model.SchematicDirectory, "Board.csch"));
        string faults = string.Join("\n", run.Findings.Where(f => f.Severity is CircuitRF.Diagnostics.DiagnosticSeverity.Error).Select(f => f.Diagnostic.Render()));
        Assert.True(faults.Length == 0, faults);

        Assert.Equal(8, View3d("Board").Solids.Count(s => s.Name.Contains("/bump/", StringComparison.Ordinal)));   // a post and a cap each

        string gerbers = Path.Combine(_root, "gerber");
        Directory.CreateDirectory(gerbers);
        CircuitRF.Design.Layout.Interchange.GerberExport.Write(gerbers, "Board", CircuitRF.Design.Layout.Interchange.GerberExport.Analyze(CellOf(board), _pcb, 1000, vm.Model, null));
        Assert.Equal(2, Directory.GetFiles(gerbers).Count(f => File.ReadAllText(f).Contains("C,0.09", StringComparison.Ordinal)));   // copper, and the mask over it

        vm.ConvertSelectedInstanceLands();
        Assert.Equal((8, PartLands.None), (vm.Model.Shapes.Count, vm.Model.Instances[0].Lands));
        AssertJoined();
        vm.UndoRedo.Undo();
        Assert.Equal((0, PartLands.Automatic), (vm.Model.Shapes.Count, vm.Model.Instances[0].Lands));

        IReadOnlyList<BumpPlacer.Pad> Left(int home)
        {
            var now = shell.PlanBumps(vm, vm.Model.Instances[0])!;
            return now.Pads(now.Homes[home], now.Types(now.Homes[home]).Single(t => t.Name == "Cu pillar 75"));
        }
        void Add(CircuitRF.Ui.Layout.AddBumpsPlan plan, int home)
        {
            var type = plan.Types(plan.Homes[home]).Single(t => t.Name == "Cu pillar 75");
            shell.DrawBumps(vm, vm.Model.Instances[0], plan, new(plan.Homes[home], type, plan.Pads(plan.Homes[home], type)));
        }
        void AssertJoined()
        {
            var joints = PackageBonds.WithParts(vm.Model, board, vm.Technology!).Parts.Parts.Single().Joints;
            Assert.Equal(4, joints.Count);
            Assert.All(joints, j => Assert.Equal(BumpEnd.Joined, j.End));
        }
    }

    /// <summary>A package with balls on its bottom metal, a die face down on its top, and another package on the pads around that die, on a board:
    /// each joint in height and plan, the lands the board gets, the nets through three levels, and the same stack on the board's bottom.</summary>
    [Fact]
    public void APackageOnAPackage()
    {
        Bumped("Die", Pillar(60, cap: 20), Pillar(60, cap: 20), 25);
        var module = ShippedTechnologies.Load("module-4layer_laminate_0.3mm");
        Assert.NotNull(BumpTypes.Install(module, "Package ball 300", PlacementSide.Bottom));
        Assert.Equal("Metal 4 (Pads)", module.Bumps[0].On);
        TechPersistence.SaveToFile(Path.Combine(_root, "module.ctech"), module);
        int ball = module.Bumps[0].Layer.Layer;
        (long X, long Y)[] balls = [(-1500, 1000), (1500, 1000), (1500, -1000)];   // no turn or mirror of the three is itself
        LayoutShape[] Balls() => [.. balls.SelectMany(b => new LayoutShape[] { Square(4, b.X, b.Y, 150), new CircleShape { Layer = new LayerKey(ball, 0), Cx = b.X * 1000, Cy = b.Y * 1000, R = 150_000 } })];
        LayoutPin[] Pins(int layer, string of) => [.. balls.Select((b, i) => Pin($"{of}{i + 1}", b.X, b.Y, layer))];
        LayoutShape[] body = [Rect(2, -2000, -1500, 2000, 1500)];
        Cell("Upper", "module", [.. Balls(), .. body], Pins(4, "U"));
        Cell("Lower", "module", [.. Balls(), .. body, .. balls.Select(b => Square(1, b.X, b.Y, 150)), .. Lands(1, [.. Pads.Select(p => (-p.X, p.Y))])],
             [.. Pins(4, "L"), .. Pins(1, "T")], Place("Die", "D1", mirror: true, faceDown: true));

        (double, double)[] at = [.. balls.Select(b => (5000.0 - b.Y, (double)b.X))];   // a quarter turn
        foreach (bool bottom in new[] { false, true })
        {
            string board = bottom ? "Under" : "Board";
            LayoutInstance On(string cell, string name) => Place(cell, name, x: 5000, turn: 90, mirror: bottom, bottom: bottom);
            string clay = Cell(board, "pcb", [], [], On("Lower", "A"), On("Upper", "B"));
            var view = LayoutPersistence.LoadFromFile(clay);
            var parts = PackageBonds.WithParts(view, clay, _pcb).Parts.Parts;
            Assert.All(parts, p => Assert.Equal((3, true), (p.Joints.Count, p.Joints.All(j => j.End == BumpEnd.Joined))));
            Assert.Equal([null, "A", "A", "A"], [parts[0].Joints[0].Under, .. parts[1].Joints.Select(j => j.Under)]);
            Assert.Equal(220_000, parts[0].RestsNm - (bottom ? 0 : (long)Math.Round(BoardTop * 1e9)));
            Assert.Equal(220_000, parts[1].Joints[0].ToNm - parts[1].Joints[0].FromNm);

            // The board gets three lands, all of the lower package's balls; the upper one's are the lower one's pads.
            var copper = BumpLands.Of(view.Instances, Path.GetDirectoryName(clay)!, _pcb).OfType<CircleShape>().Where(c => c.Layer.Layer == (bottom ? BottomCopper : 1)).ToList();
            if (!bottom) Assert.Equal(at.Order(), copper.Select(c => (Math.Round(c.Cx / 1000.0), Math.Round(c.Cy / 1000.0))).Order());
            Assert.Equal(3, copper.Count);

            var (a, b) = (Nets(clay, "A"), Nets(clay, "B"));
            foreach (int n in new[] { 1, 2, 3 }) Assert.Equal(a[$"T{n}"], b[$"U{n}"]);
            Assert.Equal(6, a.Values.Distinct().Count());
        }
        Assert.Equal(4, View3d("Lower").Solids.Count(s => s.Name.Contains("/bump/", StringComparison.Ordinal) && s.Name.EndsWith("cap", StringComparison.Ordinal)));
    }

    /// <summary>Add Bumps… on a package that stands face up offers its bottom metal and a package ball, in the package or on the board under it.</summary>
    [Fact]
    public void BallsOnAPackage()
    {
        string board = Cell("Board", "pcb", [], [], Place("Package", "A", x: 5000));
        TechPersistence.SaveToFile(Path.Combine(_root, "module.ctech"), ShippedTechnologies.Load("module-4layer_laminate_0.3mm"));
        (long X, long Y)[] pads = [(-1500, 1000), (1500, 1000), (1500, -1000)];
        Cell("Package", "module", [.. pads.SelectMany(p => new[] { Square(1, p.X, p.Y, 100), Square(4, p.X, p.Y, 200) }), Rect(2, -2000, -1500, 2000, 1500)],
             [.. pads.Select((p, i) => Pin($"T{i + 1}", p.X, p.Y, 1)), .. pads.Select((p, i) => Pin($"B{i + 1}", p.X, p.Y, 4))]);
        var shell = new CircuitRF.Ui.ViewModels.WorkspaceViewModel();
        var vm = shell.GetOrCreateLayoutSession(board);
        vm.SelectInstance(0);
        foreach (int home in new[] { 1, 0 })
        {
            Assert.True(vm.CanAddBumps(0));
            var plan = shell.PlanBumps(vm, vm.Model.Instances[0])!;
            Assert.Equal(["Metal 1", "Metal 4 (Pads)"], plan.Metals.Select(m => m.Name));
            Assert.Equal(("Metal 4 (Pads)", "Package ball 300"), (plan.Metal!.Name, plan.FirstType(plan.Homes[home])));
            var type = plan.Types(plan.Homes[home]).Single(t => t.Name == "Package ball 300");
            shell.DrawBumps(vm, vm.Model.Instances[0], plan, new(plan.Homes[home], type, plan.Pads(plan.Homes[home], type)));
            var part = PackageBonds.WithParts(vm.Model, board, vm.Technology!).Parts.Parts.Single();
            Assert.Equal((3, true, (long)Math.Round(BoardTop * 1e9) + 220_000), (part.Joints.Count, part.Joints.All(j => j.End == BumpEnd.Joined), part.RestsNm));
            if (home == 1) vm.UndoRedo.Undo();
        }
        Assert.Empty(vm.Model.Shapes);
        Assert.Equal("Metal 4 (Pads)", TechPersistence.LoadFromFile(Path.Combine(_root, "module.ctech")).Bumps.Single().On);
    }

    private IReadOnlyList<string> Notes(string clay)
        => [.. LayoutRead.Read(LayoutPersistence.LoadFromFile(clay), clay, CellOf(clay), _pcb).Notes.Select(n => n.Render())];

    /// <summary>A bump over bare board, and one across two lands.</summary>
    [Fact]
    public void HowABumpEnds()
    {
        Bumped("Die", Pillar(60), Pillar(60), 25);
        string clay = Cell("Board", "pcb", [.. Lands(1, (400, 200)), Rect(1, -340, 205, -302, 295), Rect(1, -298, 205, -260, 295), .. Lands(1, (-350, -200))], [], Place("Die", "D1", mirror: true, faceDown: true));
        var joints = PackageBonds.WithParts(LayoutPersistence.LoadFromFile(clay), clay, _pcb).Parts.Parts.Single().Joints;
        Assert.Equal([BumpEnd.Joined, BumpEnd.TwoNets, BumpEnd.Joined, BumpEnd.OverNoMetal], joints.Select(j => j.End));
        // The two halves joined elsewhere are one net.
        clay = Cell("Board", "pcb", [.. Lands(1, (400, 200)), Rect(1, -340, 205, -302, 295), Rect(1, -298, 205, -260, 295), Rect(1, -340, 295, -260, 310), .. Lands(1, (-350, -200))], [],
                    Place("Die", "D1", mirror: true, faceDown: true));
        Assert.Equal(BumpEnd.Joined, PackageBonds.WithParts(LayoutPersistence.LoadFromFile(clay), clay, _pcb).Parts.Parts.Single().Joints[1].End);
    }

    /// <summary>What check says of whole parts: one held only along an edge, and one sunk into another by its gap.</summary>
    [Fact]
    public void APartThatTipsAndPartsInOneSpace()
    {
        Bumped("Die", Pillar(60), Pillar(60), 25);
        string[] Said(LayoutShape[] lands, params LayoutInstance[] placed)
        {
            string clay = Cell("Board", "pcb", lands, [], placed);
            return [.. Bumps.Problems(PackageBonds.WithParts(LayoutPersistence.LoadFromFile(clay), clay, _pcb).Parts, 1000).Select(p => p.Text).Where(t => !t.Contains("ends over no metal"))];
        }
        static LayoutInstance Die(string name) => Place("Die", name, mirror: true, faceDown: true);
        Assert.Empty(Said(Lands(1, (400, 200), (-300, 250), (-350, -200), (100, -250)), Die("D1")));
        Assert.Equal(["D1: its bumps are all to one side of its middle."], Said(Lands(1, (400, 200), (-300, 250)), Die("D1")));
        var up = Place("Die", "D2");
        up.StandoffDbu = -20_000;
        Assert.Equal(["D1 and D2 take up the same space."], Said(Lands(1, (400, 200), (-300, 250), (-350, -200), (100, -250)), Die("D1"), up));
    }

    /// <summary>A bump's height and diameter follow a variable of the 3D view that places the layout, and the die rises with it.</summary>
    [Fact]
    public void ABumpsSizeFollowsAVariable()
    {
        Bumped("Die", Pillar(60, cap: 20), Pillar(60, cap: 20), 25);
        Cell("Board", "pcb", Lands(1, [.. Pads.Select(p => (-p.X, p.Y))]), [], Place("Die", "D1", mirror: true, faceDown: true));
        var e = View3d("Board", (doc, inst) =>
        {
            doc.Variables.Add(new CircuitRF.Design.ThreeD.C3dVariable { Name = "h", Expression = "80", Unit = "Um" });
            inst.Params = new() { ["P60 40.Height"] = new("h"), ["P60 40.Diameter"] = new("h/2"), ["P60 41.Height"] = new("h") };
        });
        AssertPads(Pads.Select(p => ((double)-p.X, (double)p.Y)), PadSolids(e, "D1"), BoardTop + 80e-6);
        var b = Em3dProblem.Bounds(e.Solids.Single(s => s.Name == "U1/D1/bump/1").Primitive);
        Assert.Equal(BoardTop + 80e-6, b.Item6, 9);
        Assert.Equal(40e-6, b.Item4 - b.Item1, 1e-6);
        Assert.Contains("sizes the bump type 'P9', which nothing", View3d("Board", (_, inst) => inst.Params = new() { ["P9.Height"] = new("80") }).Refusals.Single());
    }

    /// <summary>The assembly house's rules for bumps. By hand: bump 1 has another net 32 µm from it, bump 2's land ends 20 µm from its middle, bump 3 has
    /// metal 22 µm away that is joined to its own land further off, and bump 4 is in the middle of a 90 µm land.</summary>
    [Fact]
    public void WhatTheAssemblyHouseCanDo()
    {
        Bumped("Die", Pillar(60), Pillar(60), 25);
        var die = Place("Die", "D1", mirror: true, faceDown: true);
        LayoutShape[] board = [.. Lands(1, (400, 200), (-350, -200), (100, -250)), Rect(1, 457, 155, 470, 245), Rect(1, -345, 205, -280, 295),
                               Rect(1, -303, -400, -290, -155), Rect(1, -395, -400, -385, -155), Rect(1, -395, -400, -290, -390)];
        List<string> Said(string rule, string? fill = null)
        {
            die.GapFill = fill;
            string clay = Cell("Board", "pcb", board, [], die);
            WasmPersistence.SaveToFile(Path.Combine(_root, "house.wasm"), new WasmFile { Name = "House", Process = [new WasmRule { Name = "Rule", Expression = rule }] });
            WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = "pcb.ctech", DefaultAssemblyRef = "house.wasm" });
            var vm = new LayoutEditorViewModel(LayoutPersistence.LoadFromFile(clay), clay) { ResolveAssemblyRules = () => WasmResolver.ForWorkspaceOf(clay) };
            vm.ApplyTechResolution(new TechResolution(_pcb, null, TechResolutionSource.WorkspaceDefault, []));
            vm.ResolveTechAt = (techRef, dir) => TechnologyResolver.ResolveForDocument(techRef, Path.Combine(dir, "x.clay"), Path.Combine(_root, ".cws"), new TechnologyCache()).Resolution;
            var found = vm.RunDrc().Violations.Where(v => v.IsAssembly).ToList();
            Assert.Contains("House", vm.DrcAssemblyText);
            return [.. found.Select(v => v.MeasuredText![..v.MeasuredText!.IndexOf(". The rule", StringComparison.Ordinal)]).Order()];
        }
        Assert.Equal(["D1/bump/1: margin 32 µm", "D1/bump/2: margin 20 µm"], Said("placement_margin(all) >= 40um"));
        Assert.Equal(["D1/bump/2 and D1/bump/3: pitch 452.8 µm"], Said("bump_pitch(\"P60 40\") >= 500um"));
        Assert.Empty(Said("bump_pitch(ball) >= 500um"));
        Assert.Equal(["D1: gap 60 µm"], Said("underfill_gap(all) >= 70um", "Underfill"));
        Assert.Empty(Said("underfill_gap(all) >= 70um"));

        Assert.Equal("bump_pitch(\"P60, wide\") >= 5mil", DrcPredicateParser.Parse("bump_pitch(\"P60, wide\")>=5mil").ToString());
        foreach (string wrong in new[] { "bump_pitch(Cu pillar 75) >= 5mil", "bump_pitch(all) >= wire_spacing(all)", "bump_pitch(ball) >= 5mil && bump_pitch(pillar) >= 4mil", "bump_pitch(\"P60) >= 5mil" })
            Assert.False(DrcPredicateParser.TryParse(wrong, out _, out _));
    }
}
