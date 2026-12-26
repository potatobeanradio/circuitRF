// A board (PCB) holding a packaged IC drawn in a laminate's technology, which holds a die drawn in an MMIC's, and the same die bare on the board.
// Every technology has a metal on key (1,0).

using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.PictureData;
using CircuitRF.WBond;
using CircuitRF.Design.Layout.Em3d;
using CircuitRF.Design.Layout.Footprints;
using CircuitRF.Design.Layout.Lvs;
using CircuitRF.Design.ThreeD;
using CircuitRF.Design.Workspace;
using CircuitRF.Render;
using CircuitRF.Ui.Layout;
using SkiaSharp;
using Xunit;

namespace CircuitRF.Ui.Tests;

[Collection(SkiaFontsTypefaceCollection.Name)]
public sealed class MixedTechnologyLayoutTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "crf-mixtech-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly Technology _pcb = StarterTechnologies.Pcb2Layer(), _laminate = StarterTechnologies.Pcb2Layer(), _mmic = StarterTechnologies.MmicGaAs();
    private readonly string _board;

    public void Dispose() { try { Directory.Delete(_root, true); } catch { /* best effort */ } }

    public MixedTechnologyLayoutTests()
    {
        Directory.CreateDirectory(_root);
        // The laminate's two metals: the die side first, its lands underneath.
        _laminate.Name = "Laminate";
        _laminate.Layers.Single(l => l.Key == new LayerKey(1, 0)).Name = "Cavity Metal";
        foreach (var (file, tech) in new[] { ("pcb", _pcb), ("laminate", _laminate), ("mmic", _mmic) })
            TechPersistence.SaveToFile(Path.Combine(_root, file + ".ctech"), tech);
        WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = "pcb.ctech" });

        Cell("Die", "mmic", [Rect(1, -450, -50, -350, 50), Rect(1, 350, -50, 450, 50), Rect(9, -500, -300, 500, 300)],
             [Pin("1", -400, 0, 1), Pin("2", 400, 0, 1)]);
        Cell("IC", "laminate", [Rect(1, -900, -900, 900, 900), Rect(Lands, -1900, -250, -1300, 250), Rect(Lands, 1300, -250, 1900, 250)],
             [Pin("IN", -1600, 0, Lands), Pin("OUT", 1600, 0, Lands)], ("Die", 0, 0, "U1"));
        _board = Cell("Board", "pcb", [Rect(1, -6000, -250, -1250, 250), Rect(1, 1250, -250, 6000, 250), Rect(1, 8000, -1000, 10000, 1000)],
                      [], ("IC", 0, 0, "X1"), ("Die", 9000, 0, "X2"));
    }

    private int Lands => _laminate.Stackup.Layers.Last(l => l.Kind == StackupKind.Conductor).DrawingLayers[0].Layer;

    private static RectShape Rect(int layer, long x1, long y1, long x2, long y2)
        => new() { Layer = new LayerKey(layer, 0), X1 = x1 * 1000, Y1 = y1 * 1000, X2 = x2 * 1000, Y2 = y2 * 1000 };

    private static LayoutPin Pin(string name, long x, long y, int layer)
        => new() { Name = name, X = x * 1000, Y = y * 1000, WidthDbu = 100_000, Layer = new LayerKey(layer, 0) };

    private string Cell(string name, string tech, LayoutShape[] shapes, LayoutPin[] pins, params (string Cell, long X, long Y, string Des)[] placed)
    {
        string dir = CellFolder.CreateCellFolder(_root, name), sub = CellFolder.SubFolderPath(dir, ViewType.Layout);
        Directory.CreateDirectory(sub);
        var view = new LayoutView { DbuPerMicron = 1000, TechRef = $"../../{tech}.ctech" };
        view.Shapes.AddRange(shapes);
        view.Pins.AddRange(pins);
        foreach (var (cell, x, y, des) in placed)
            view.Instances.Add(new LayoutInstance { CellRef = $"../../{cell}", X = x * 1000, Y = y * 1000, Mag = 1, RefDes = des });
        string clay = Path.Combine(sub, name + ".clay");
        LayoutPersistence.SaveToFile(clay, view);
        if (pins.Length > 0)
        {
            var symbol = new Symbol(primitives: [new LinePrimitive(SymbolColorRole.SymbolLine, SymbolStrokeTier.Normal, -100, 0, 100, 0)],
                                    pins: [.. pins.Select((q, i) => new SymbolPin(400 * i - 200, 0, i + 1, q.Name))], portCount: pins.Length);
            string drawn = CellFolder.SubFolderPath(dir, ViewType.Symbol);
            Directory.CreateDirectory(drawn);
            SymbolPersistence.SaveToFile(Path.Combine(drawn, name + ".csym"), symbol);
        }
        return clay;
    }

    [Fact]
    public void ADieInsideThePackage_IsDrawnInItsOwnLayers()
    {
        SKColor At()
        {
            CellLayoutResolver.InvalidateUnder(_root);
            using var surface = SKSurface.Create(new SKImageInfo(400, 400));
            surface.Canvas.Clear(SKColors.White);
            var view = LayoutPersistence.LoadFromFile(_board);
            LayoutRenderer.Draw(surface.Canvas, view, _pcb, new LayoutViewport(-2_000_000, -2_000_000, 1e-4, 400, 400),
                                new LayoutRenderOptions { Theme = LayoutRenderTheme.Light, ShowGrid = false, BaseDir = Path.GetDirectoryName(_board)! });
            using var image = surface.Snapshot();
            using var map = SKBitmap.FromImage(image);
            return map.GetPixel(200, 200 + 20);   // in the die's body, off its pads
        }
        var before = At();
        _mmic.Layers.Single(l => l.Key == new LayerKey(9, 0)).Color = new Rgba(255, 0, 0, 255);
        TechPersistence.SaveToFile(Path.Combine(_root, "mmic.ctech"), _mmic);
        Assert.NotEqual(before, At());
    }

    [Fact]
    public void NoneOfTheirMetalIsTheBoards()
    {
        var view = LayoutPersistence.LoadFromFile(_board);
        var flat = LayoutDesignFlatten.Flatten(view, CellOf(_board), _pcb, null, null);
        Assert.Equal(3, flat.Shapes.Count(s => s.Layer == new LayerKey(1, 0)));
        Assert.Equal(["Die", "IC"], flat.Chips!.Select(c => Path.GetFileName(c)!).Order());
    }

    [Fact]
    public void Flattened_ALayerLeftUnknownIsNotTheBoardsLayerOfThatNumber_AndTheDieInsideStaysPlaced()
    {
        var view = LayoutPersistence.LoadFromFile(_board);
        var vm = new LayoutEditorViewModel(view, _board) { Technology = _pcb };
        vm.ResolveTechAt = (techRef, dir) => TechnologyResolver.ResolveForDocument(techRef, Path.Combine(dir, "x.clay"), null, new TechnologyCache()).Resolution;
        vm.SelectInstance(0);
        var asked = vm.CheckFlattenCrossTechMapping(allLevels: true);
        Assert.Equal(LayerMatchKind.SameKeyDifferentName, asked!.Single(r => r.Source == new LayerKey(1, 0)).Match);
        vm.CommitFlattenAllLevels(asked);   // as proposed: that one is kept as unknown

        Assert.Equal(3, view.Shapes.Count(s => s.Layer == new LayerKey(1, 0)));   // the board's own
        Assert.Single(view.Shapes, s => !_pcb.Layers.Any(l => l.Key == s.Layer));
        Assert.Equal(2, view.Instances.Count(i => i.CellRef.EndsWith("Die", StringComparison.Ordinal)));
    }

    [Fact]
    public void Lvs_ThePackagesLandsAreOnTheBoard_AndTheDiesPadsAreNot()
    {
        var read = LayoutRead.Read(LayoutPersistence.LoadFromFile(_board), _board, CellOf(_board), _pcb);
        var pins = read.Devices.Where(d => d.Designator is "X1" or "X2").SelectMany(d => d.Terminals.Select(t => (d.Designator, t.Name, t.NetIndex))).ToList();
        int Net(string part, string pin) => pins.Single(p => p.Designator == part && p.Name == pin).NetIndex;
        Assert.Equal(4, pins.Count);
        Assert.Equal(4, pins.Select(p => p.NetIndex).Distinct().Count());
        Assert.True(Net("X1", "IN") >= 0 && Net("X1", "OUT") >= 0);
        // The bare die stands on the board's metal, and its pads are on top of it.
        var net = read.Nets[Net("X2", "1")];
        Assert.Empty(read.Notes.Where(n => n.ToString().Contains("mapping")));
        Assert.NotNull(net);
    }

    /// <summary>The package's own bond wires: drawn where its placement puts them, and named when one cannot be built.</summary>
    [Fact]
    public void ThePackagesBondWires_AreSeenOnTheBoard_AndABadOneIsSaid()
    {
        void Bond(long loop)
        {
            var wires = new WBondDesign();
            wires.Arrays.Add(new WireArray { Name = "IN", Wires = { new Wire { DiameterNm = 25_400, Material = "Gold",
                Points = { new(-800_000, 0, 0), new(-600_000, 0, loop), new(-400_000, 0, 0) } } } });
            WBondIo.WriteFile(Path.Combine(_root, "IC", "layout", "IC.wBond"), wires);
            CellLayoutResolver.InvalidateUnder(_root);
        }
        Bond(1_850_000);   // over pads 1.73 mm up
        var board = LayoutPersistence.LoadFromFile(_board);
        var ic = board.Instances[0];
        (ic.X, ic.Y, ic.RotationDegrees) = (1_000_000, 2_000_000, 90);
        var step = CellHierarchy.ResolveForWalk(ic, Path.GetDirectoryName(_board)!, new HashSet<string>(), 0, _pcb);
        var wire = Assert.Single(PlacedWires.Of(step.SourceView!, step.ResolvedCellDir!).Wires);
        Assert.Equal([1_000_000, 1_200_000, 1_000_000, 1_400_000, 1_000_000, 1_600_000], PlacedWires.Through(wire.XyNm, ic, 0, 0, 1000).Select(v => Math.Round(v)));
        var built = View3d();
        Assert.True(built.Solids.Any(s => s.Name.StartsWith("U1/X1/wire/IN/1", StringComparison.Ordinal)), string.Join(" ", built.Refusals.Concat(built.Warnings)));

        Bond(900_000);   // far below them: it turns too sharply to be a solid
        Assert.Contains("X1 cannot be put in 3D: Wire wire/IN/1", string.Join(" ", View3d().Refusals));
    }

    /// <summary>A picture's data says a part has layers of its own, and what is rebuilt from it has none of them.</summary>
    [Fact]
    public void ThePicturesDrawing_RebuiltHasNoneOfTheirMetal()
    {
        var view = LayoutPersistence.LoadFromFile(_board);
        var block = LayoutPictureData.Build(view, _pcb, Path.GetDirectoryName(_board)!, new LayoutViewport(-20_000_000, -20_000_000, 1e-5, 400, 400));
        var drawing = PictureDataReader.Parse(block.Json).Drawing!;
        Assert.Equal([1, 2], drawing.Cells.Select(c => c.Technology!.Value).Distinct().Order());
        Assert.DoesNotContain("Laminate", block.Json, StringComparison.Ordinal);   // which technology is not the picture's to say
        var made = PictureLayoutImport.Import(drawing, _root, "Again", _pcb);
        Assert.Single(made.CreatedCellDirs);
        Assert.Equal(2, made.Warnings.Count(w => w.Contains("its own technology")));
    }

    [Fact]
    public void In3D_TheDieStandsOnThePackage_AndThePackageOnTheBoard()
    {
        var built = View3d();
        double Bottom(string prefix) => built.Solids.Where(s => s.Name.StartsWith(prefix, StringComparison.Ordinal)).Min(s => Em3dProblemBounds(s).Lo);
        double Top(string prefix, string not) => built.Solids.Where(s => s.Name.StartsWith(prefix, StringComparison.Ordinal) && !s.Name.StartsWith(not, StringComparison.Ordinal))
                                                                 .Max(s => Em3dProblemBounds(s).Hi);
        Assert.Equal(Top("U1/X1/", "U1/X1/U1/"), Bottom("U1/X1/U1/"), 9);
        Assert.True(Bottom("U1/X1/") > 0);
    }

    [Fact]
    public void In3D_APlacementCanNameItsLayer_AndTheGapAboveIt()
    {
        double Underside() => View3d().Solids.Where(s => s.Name.StartsWith("U1/X2/", StringComparison.Ordinal)).Min(s => Em3dProblemBounds(s).Lo);
        void Set(string? layer, long gap)
        {
            var view = LayoutPersistence.LoadFromFile(_board);
            (view.Instances[1].StandsOn, view.Instances[1].StandoffDbu) = (layer, gap);
            LayoutPersistence.SaveToFile(_board, view);
        }
        double automatic = Underside();
        Set(null, 50_000);
        Assert.Equal(automatic + 50e-6, Underside(), 9);
        var copper = _pcb.Stackup.Layers.Where(l => l.Kind == StackupKind.Conductor).ToList();
        var between = _pcb.Stackup.Layers.SkipWhile(l => l != copper[0]).Skip(1).First(l => l.Kind == StackupKind.Dielectric);
        Set(between.Name, 0);
        Assert.Equal(automatic - copper[0].ThicknessDbu * 1e-9, Underside(), 9);   // under the copper, on the board's laminate
    }

    /// <summary>A stack is as high as what is under each part there: bare substrate beside the pads, or a die the cell below holds.</summary>
    [Fact]
    public void In3D_AStackedPartStandsOnWhatIsUnderIt()
    {
        Stack(("IC", 0, 0, "X1"), ("Chip", 0, 0, "S1"), ("Base", 9000, 0, "X2"), ("Chip", 9000, 0, "S2"), ("Chip", 9400, 0, "S3"));
        var solids = View3d().Solids;
        double Bottom(string part) => solids.Where(s => s.Name.StartsWith($"U1/{part}/", StringComparison.Ordinal)).Min(s => Em3dProblemBounds(s).Lo);
        double Substrate(string part) => solids.Where(s => s.Name.StartsWith($"U1/{part}/", StringComparison.Ordinal) && s.Material.Contains("GaAs")).Max(s => Em3dProblemBounds(s).Hi);
        double Top(string part) => solids.Where(s => s.Name.StartsWith($"U1/{part}/Metal1", StringComparison.Ordinal)).Max(s => Em3dProblemBounds(s).Hi);
        Assert.Equal(Substrate("X1/U1"), Bottom("S1"), 9);   // on the die inside the package, between its pads
        Assert.Equal(Substrate("X2"), Bottom("S2"), 9);
        Assert.Equal(Top("X2"), Bottom("S3"), 9);            // on a pad
        Assert.True(Top("X2") > Substrate("X2"));
    }

    /// <summary>The underside of a stacked part, and a wire to its top, are on it and on what it stands on, never on the board under the stack.</summary>
    [Fact]
    public void Lvs_AStackedPartIsOnThePartUnderIt()
    {
        Stack(("Chip", 8200, 0, "S0"), ("Base", 9000, 0, "X2"), ("Chip", 9000, 0, "S2"), ("Chip", 9400, 0, "S3"));
        var wires = new WBondDesign();
        wires.Arrays.Add(new WireArray { Name = "G", Wires = { new Wire { DiameterNm = 25_400, Material = "Gold",
            Points = { new(9_400_000, 0, 212_000), new(8_800_000, 0, 500_000), new(8_600_000, 0, 106_000) } } } });
        var read = LayoutRead.Read(LayoutPersistence.LoadFromFile(_board), _board, CellOf(_board), _pcb, out _, out _,
                                   wbonds: [new AssemblyWBond("W1", wires, false, false)]);
        int Net(string part, string pin) => read.Devices.Single(d => d.Designator == part).Terminals.Single(t => t.Name == pin).NetIndex;
        Assert.NotEqual(Net("S0", "B"), Net("S2", "B"));    // S0 is on the board's land; S2 is on bare substrate over it
        Assert.Equal(Net("X2", "2"), Net("S3", "B"));       // on the die's pad
        var wire = read.Devices.Single(d => d.Terminals.Any(t => t.Name == "G.i")).Terminals;
        Assert.Equal([Net("S3", "T"), Net("X2", "1")], wire.Select(t => t.NetIndex));
    }

    /// <summary>Two dies in a layout of their own process: one die until each is said to be separate, in 3D and in LVS, with a warning.</summary>
    [Fact]
    public void ADieOfTheSameTechnologyIsSeparateWhenItsPlacementSaysSo()
    {
        Stack(("Pair", 9000, 0, "P"));
        string clay = Cell("Pair", "chip", [], [], ("Base", 0, 0, "A"), ("Chip", 400, 0, "B"));
        Assert.Equal(["GaAs"], View3d().Solids.Where(s => s.Name.StartsWith("U1/P/", StringComparison.Ordinal) && s.Material.Contains("GaAs")).Select(s => s.Name.Split('/')[^1]));
        var chip = TechPersistence.LoadFromFile(Path.Combine(_root, "chip.ctech"));
        var view = LayoutPersistence.LoadFromFile(clay);
        Assert.Contains("A and B overlap", Assert.Single(ChipCells.DrawnAsOne(view.Instances, Path.GetDirectoryName(clay)!, chip)));

        foreach (var i in view.Instances) i.StackedDie = true;
        LayoutPersistence.SaveToFile(clay, view);
        CellLayoutResolver.InvalidateUnder(_root);
        view = LayoutPersistence.LoadFromFile(clay);
        Assert.Empty(ChipCells.DrawnAsOne(view.Instances, Path.GetDirectoryName(clay)!, chip));
        var solids = View3d().Solids;
        (double Lo, double Hi) Of(string part, string layer) => Em3dProblemBounds(solids.Single(s => s.Name.StartsWith($"U1/P/{part}/{layer}", StringComparison.Ordinal)));
        Assert.Equal(Of("A", "GaAs").Hi + 3e-6, Of("B", "Backside Metal").Lo, 9);   // on the pad of the one below
        var read = LayoutRead.Read(view, clay, CellOf(clay), chip);
        int Net(string part, string pin) => read.Devices.Single(d => d.Designator == part).Terminals.Single(t => t.Name == pin).NetIndex;
        Assert.Equal(Net("A", "2"), Net("B", "B"));
        Assert.NotEqual(Net("A", "2"), Net("B", "T"));
    }

    /// <summary>One cell can be a stacked die at one placement and artwork at another: the answer is the placement's, wherever a cell's is kept.</summary>
    [Fact]
    public void StackedDieIsOfThePlacement_NotOfTheCell()
    {
        Stack();
        string clay = Cell("Pair", "chip", [Rect(1, -900, -900, -800, -800)], [], ("Chip", 0, 0, "A"), ("Chip", 1000, 0, "B"));
        var chip = TechPersistence.LoadFromFile(Path.Combine(_root, "chip.ctech"));
        var vm = new LayoutEditorViewModel(LayoutPersistence.LoadFromFile(clay), clay) { Technology = chip };
        vm.SelectInstance(0);
        Assert.False(vm.StackedDieOf(vm.Model.Instances[0]));
        vm.SetSelectedInstanceStackedDie(true);
        Assert.Equal([true, false], vm.Model.Instances.Select(i => i.StackedDie));

        var flat = LayoutDesignFlatten.Flatten(vm.Model, CellOf(clay), chip, null, null);
        Assert.Equal(1 + 2, flat.Shapes.Count(s => s is RectShape));   // its own, and B's two
        Assert.Equal(["Chip"], flat.Chips!.Select(Path.GetFileName));
        var keys = CellHierarchy.OccupiedLayerKeys(vm.Model, Path.GetDirectoryName(clay)!, chip)!;
        Assert.Contains(new LayerKey(30, 0), keys);

        var block = LayoutPictureData.Build(vm.Model, chip, Path.GetDirectoryName(clay)!, new LayoutViewport(-20_000_000, -20_000_000, 1e-5, 400, 400));
        var made = PictureLayoutImport.Import(PictureDataReader.Parse(block.Json).Drawing!, _root, "Again", chip);
        Assert.Equal([true, false], LayoutPersistence.LoadFromFile(made.ViewPath!).Instances.Select(i => i.StackedDie));

        vm.CommitFlattenAllLevels();
        Assert.Equal(1 + 2, vm.Model.Shapes.Count(s => s is RectShape));   // flattened, it is artwork after all
        Assert.Single(vm.Model.Instances);
    }

    /// <summary>With everything in the Layers list off nothing is left: not a chip, its pins or its face-down outline, a bond wire, nor a placed
    /// cell's artwork on a layer the board does not have. What is not drawn is not picked, and it all comes back.</summary>
    [Fact]
    public void WithEveryRowOfTheLayersListOff_NothingIsDrawn()
    {
        Cell("Mark", "pcb", [Rect(77, -500, -500, 500, 500)], []);
        var view = LayoutPersistence.LoadFromFile(_board);
        view.Instances.Add(new LayoutInstance { CellRef = "../../Mark", X = 0, Y = 4_000_000, Mag = 1, RefDes = "M" });
        view.Instances.Add(new LayoutInstance { CellRef = "../../Die", X = 0, Y = -4_000_000, Mag = 1, RefDes = "F", FaceDown = true });
        var vm = new LayoutEditorViewModel(view, _board);
        vm.ApplyTechResolution(new TechResolution(_pcb, Path.Combine(_root, "pcb.ctech"), TechResolutionSource.WorkspaceDefault, []));
        var wires = new WBondDesign();
        wires.Arrays.Add(new WireArray { Name = "G", Wires = { new Wire { DiameterNm = 25_400, Material = "Gold", Points = { new(-3_000_000, 3_000_000, 100_000), new(0, 3_000_000, 500_000), new(3_000_000, 3_000_000, 100_000) } } } });
        vm.AttachWireDesign(wires, Path.ChangeExtension(_board, ".wBond"));

        var vp = LayoutViewport.ZoomToFit(new Bbox(-7_000_000, -7_000_000, 11_000_000, 7_000_000), 600, 400, 0.05);
        byte[] Draw(LayoutView drawn)
        {
            using var surface = SKSurface.Create(new SKImageInfo(600, 400));
            vm.NotePlaced(LayoutRenderer.Draw(surface.Canvas, drawn, vm.DrawTechnology, vp, new LayoutRenderOptions { Theme = LayoutRenderTheme.Light, BaseDir = vm.InstanceBaseDir, ShowPCellPins = true }));
            if (ReferenceEquals(drawn, view)) vm.WireOverlay!.Draw(surface.Canvas, vp, LayoutRenderTheme.Light);
            using var image = surface.Snapshot();
            return image.PeekPixels().GetPixelSpan().ToArray();
        }

        var all = Draw(view);
        Assert.True(vm.HasChips && vm.HasWires);
        Assert.Contains(vm.LayerRows, r => r.Key == new LayerKey(77, 0));
        Assert.Contains(vm.PickStackForTest(8_600_000, 0, 0), p => p.Kind == LayoutPickKind.Instance);

        vm.AllListedLayersVisible = false;
        Assert.False(vm.AllListedLayersVisible);
        Assert.Equal(Draw(new LayoutView { DbuPerMicron = 1000 }), Draw(view));
        Assert.Empty(vm.PickStackForTest(8_600_000, 0, 0));
        vm.SelectAllCommand.Execute(null);
        Assert.Equal([2], vm.SelectedInstanceIndices);   // the board's own part
        var kept = vm.LayerViewToPersist()!;
        Assert.True(kept.ChipsHidden && kept.WiresHidden);

        vm.ShowAllLayersCommand.Execute(null);
        vm.DeselectAllCommand.Execute(null);
        Assert.Equal(all, Draw(view));

        vm.ChipsVisible = false;   // the board alone, its bumps' lands and wires with it
        Assert.NotEqual(all, Draw(view));
        Assert.DoesNotContain(vm.PickStackForTest(8_600_000, 0, 0), p => p.Kind == LayoutPickKind.Instance);
    }

    private void Stack(params (string Cell, long X, long Y, string Des)[] placed)
    {
        var process = StarterTechnologies.MmicGaAs();   // whose back metal is drawn
        process.Layers.Add(new LayerDef { Key = new LayerKey(30, 0), Name = "Back" });
        process.Stackup.Layers.Last(l => l.Kind == StackupKind.Conductor).DrawingLayers = [new LayerKey(30, 0)];
        TechPersistence.SaveToFile(Path.Combine(_root, "chip.ctech"), process);
        Cell("Chip", "chip", [Rect(1, -40, -40, 40, 40), Rect(30, -200, -200, 200, 200)], [Pin("T", 0, 0, 1), Pin("B", 0, 0, 30)]);
        Cell("Base", "chip", [Rect(1, -450, -50, -350, 50), Rect(1, 350, -50, 450, 50), Rect(30, -500, -300, 500, 300)], [Pin("1", -400, 0, 1), Pin("2", 400, 0, 1)]);
        Cell("IC", "laminate", [Rect(1, -900, -900, 900, 900)], [], ("Base", 0, 0, "U1"));
        Cell("Board", "pcb", [Rect(1, -6000, -250, -1250, 250), Rect(1, 1250, -250, 6000, 250), Rect(1, 7900, -1000, 10000, 1000)], [], placed);
        CellLayoutResolver.InvalidateUnder(_root);
    }

    private C3dElaboration View3d()
    {
        string dir = CellFolder.SubFolderPath(CellFolder.CreateCellFolder(_root, "View"), ViewType.ThreeD);
        Directory.CreateDirectory(dir);
        var doc = new C3dDocument { DbuPerMicron = 1000, TechRef = "../../pcb.ctech" };
        doc.Instances.Add(new C3dInstance { Name = "U1", CellRef = "../../Board", View = C3dInstanceView.Layout });
        return new C3dElaborator().Elaborate(doc, Path.Combine(dir, "View.c3d"), Path.Combine(_root, ".cws"));
    }

    private static (double Lo, double Hi) Em3dProblemBounds(CircuitRF.Engine.Em3d.Em3dSolid s)
    {
        var b = CircuitRF.Engine.Em3d.Em3dProblem.Bounds(s.Primitive);
        return (b.Item3, b.Item6);
    }

    private static string CellOf(string clay) => Path.GetDirectoryName(Path.GetDirectoryName(clay))!;
}
