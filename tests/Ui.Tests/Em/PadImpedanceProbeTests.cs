// A pad's cross-section, impedance and capacitance (PadImpedanceProbe), and its way to the side view and the Line Calculator.

using CircuitRF.Design;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Ui.Layout;

namespace CircuitRF.Ui.Tests.Em;

public class PadImpedanceProbeTests
{
    private static readonly LayerKey Top = new(1, 0);
    private static readonly LayerKey Gnd = new(2, 0);

    private static long Um(double um) => (long)Math.Round(um * LayoutUnits.DefaultDbuPerMicron);

    private static Technology Tech(double tMetalUm, double hUm, double epsr) => new()
    {
        Name = "pads",
        Layers =
        [
            new LayerDef { Key = Top, Name = "Top", Purpose = "conductor" },
            new LayerDef { Key = Gnd, Name = "Plane", Purpose = "conductor" },
        ],
        Stackup = new Stackup
        {
            Top = BoundaryCondition.Open,
            Bottom = BoundaryCondition.Open,
            Layers =
            [
                new StackupLayer { Kind = StackupKind.Conductor, Name = "Top", ThicknessDbu = Um(tMetalUm), SigmaSm = 5.8e7, DrawingLayers = [Top] },
                new StackupLayer { Kind = StackupKind.Dielectric, Name = "Core", ThicknessDbu = Um(hUm), Epsr = epsr },
                new StackupLayer { Kind = StackupKind.Conductor, Name = "Plane", ThicknessDbu = Um(35), SigmaSm = 5.8e7, DrawingLayers = [Gnd] },
            ],
        },
    };

    private static RectShape Rect(LayerKey layer, double x1, double y1, double x2, double y2, string? pin = null) =>
        new() { Layer = layer, X1 = Um(x1), Y1 = Um(y1), X2 = Um(x2), Y2 = Um(y2), Pin = pin, Component = pin is null ? null : "R1" };

    private static readonly RectShape Plane = Rect(Gnd, -12000, -12000, 12000, 12000);

    private static TraceImpedanceResult Probe(LayoutShape[] shapes, Technology tech, bool turned = false) =>
        PadImpedanceProbe.Probe(shapes, tech, LayoutUnits.DefaultDbuPerMicron,
            PadImpedanceProbe.DrawnPadAt(shapes, tech, LayoutUnits.DefaultDbuPerMicron, 0, 0, Top)!, turned: turned);

    /// <summary>A plate over a plane in air, against a boundary-element solve of the same plate made outside circuitRF.</summary>
    [Theory]
    [InlineData(1000, 1000, 0.0889)]
    [InlineData(1000, 3000, 0.2253)]
    public void Capacitance_AgreesWithASolvedPlate(double w, double l, double pF)
    {
        var tech = Tech(2, 200, 1);
        LayoutShape[] shapes = [Rect(Top, -w / 2, -l / 2, w / 2, l / 2), Plane];
        double c = Probe(shapes, tech).Pad!.CapacitanceF * 1e12;
        Assert.InRange(c / pF, 0.96, 1.04);
        Assert.Equal(c, Probe(shapes, tech, turned: true).Pad!.CapacitanceF * 1e12, 6);   // whichever way it is cut
    }

    /// <summary>A pad on a trace that ends on another pad of its net: its size is its own, and none of its net is a ground.</summary>
    [Fact]
    public void ItsOwnNet_IsNeitherItsWidthNorItsGround()
    {
        var tech = Tech(35, 200, 4.4);
        LayoutShape[] shapes = [Rect(Top, -500, -400, 500, 400), Rect(Top, 0, -100, 1500, 100), Rect(Top, 1500, -900, 2500, 900), Plane];
        var across = Probe(shapes, tech);
        Assert.True(across.Ok, across.Refusal);
        Assert.Equal((800, 1000), (Math.Round(across.WidthM * 1e6), Math.Round(across.Pad!.LengthM * 1e6)));   // the current runs along x
        var along = Probe(shapes, tech, turned: true);
        Assert.True(along.Ok, along.Refusal);
        Assert.Equal(1000, Math.Round(along.WidthM * 1e6));
        Assert.Null(along.GapLeftM ?? along.GapRightM);
    }

    [Fact]
    public void APadOnGround_SaysWhatItIsJoinedTo()
    {
        var tech = Tech(35, 200, 4.4);
        // Two spokes to a pour all round it
        LayoutShape[] poured = [Rect(Top, -500, -500, 500, 500), Rect(Top, -900, -100, 900, 100), Plane,
            Rect(Top, -3000, 800, 3000, 3000), Rect(Top, -3000, -3000, 3000, -800), Rect(Top, -3000, -3000, -800, 3000), Rect(Top, 800, -3000, 3000, 3000)];
        Assert.Contains("the copper beside it", Probe(poured, tech).Refusal);
    }

    /// <summary>A pad of a placed part is found by its pin and named; a line cell, with a pin at each end, is not a pad.</summary>
    [Fact]
    public void APlacedPartsPad_IsNamed_AndALineCellIsNone()
    {
        string root = Directory.CreateTempSubdirectory("pads").FullName;
        try
        {
            void Cell(string name, LayoutShape shape, params (string Name, double X)[] pins)
            {
                var view = new LayoutView();
                view.Shapes.Add(shape);
                foreach (var (pin, x) in pins) view.Pins.Add(new LayoutPin { Name = pin, X = Um(x), Layer = Top });
                LayoutPersistence.SaveToFile(Path.Combine(CellFolder.SubFolderPath(CellFolder.CreateCellFolder(root, name), ViewType.Layout), "main.clay"), view);
            }
            Cell("part", Rect(Top, -400, -500, 400, 500), ("7", 0));
            Cell("line", Rect(Top, -400, -500, 400, 500), ("1", -400), ("2", 400));
            var board = new LayoutView();
            board.Instances.Add(new LayoutInstance { CellRef = "../../part", X = Um(3000), Mag = 1 });
            board.Instances.Add(new LayoutInstance { CellRef = "../../line", X = Um(-3000), Mag = 1 });
            string cell = CellFolder.CreateCellFolder(root, "board");
            LayoutPad? At(double x) => PadImpedanceProbe.PadAt(board, Path.Combine(CellFolder.SubFolderPath(cell, ViewType.Layout), "main.clay"), cell, Tech(35, 200, 4.4), null, Um(x), 0, Top);
            Assert.EndsWith("7", At(3100)!.Name);
            Assert.Null(At(-3100));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    /// <summary>Board artwork that marks nothing: a compact shape is a pad, and a piece of a line or of a pour is not.</summary>
    [Fact]
    public void AnUnmarkedBoardPad_IsAPad_AndAPieceOfALineIsNone()
    {
        var view = new LayoutView();
        view.Shapes.AddRange([Plane,
            Rect(Top, -500, -400, 500, 400), Rect(Top, 400, -100, 6000, 100),             // a pad on a narrower trace
            Rect(Top, -3000, 3000, -1000, 4000), Rect(Top, -1000, 3000, 1000, 4000),      // a line in two pieces
            new CircleShape { Layer = Top, Cx = Um(-6000), Cy = 0, R = Um(400) }]);
        var vm = new LayoutEditorViewModel(view) { Technology = Tech(35, 200, 4.4) };
        Assert.Equal(800, Math.Round(vm.ProbeTraceImpedance(0, 0)!.WidthM * 1e6));
        Assert.NotNull(vm.PadAt(0, 0));
        Assert.NotNull(vm.PadAt(Um(-6000), 0));
        Assert.Null(vm.PadAt(Um(3000), 0));
        Assert.Null(vm.PadAt(Um(-2000), Um(3500)));
        Assert.Null(vm.PadAt(Um(8000), Um(8000)));
    }

    [Fact]
    public void ATrace_OpensTheSideViewToo()
    {
        var view = new LayoutView();
        view.Shapes.AddRange([Rect(Top, -5000, -200, 5000, 200), Plane]);
        var vm = new LayoutEditorViewModel(view) { Technology = Tech(35, 200, 4.4) };
        Assert.Null(vm.ProbeTraceImpedance(0, 0)!.Pad);
        Assert.True(vm.ShowSideView && vm.SideShowsTrace);
        Assert.Contains("W 400 µm", vm.TraceCut.Readout);
        Assert.False(vm.TraceCut.TurnCommand.CanExecute(null));
    }

    /// <summary>In the editor: the side view opens on the pad, it turns, and the Line Calculator is given its length.</summary>
    [Fact]
    public async Task InTheEditor_ItOpensTheSideView_Turns_AndGivesItsLength()
    {
        var view = new LayoutView();
        view.Shapes.AddRange([Rect(Top, -400, -1000, 400, 1000, pin: "2"), Plane]);
        var vm = new LayoutEditorViewModel(view) { Technology = Tech(35, 200, 4.4) };
        Assert.False(vm.ShowSideView);
        Assert.True(vm.ProbeTraceImpedance(0, 0)!.Ok);
        Assert.True(vm.ShowSideView && vm.SideShowsTrace);
        Assert.StartsWith("Pad R1.2 · Z0", vm.TraceCut.Readout);
        Assert.Contains("W 800 µm · L 2000 µm · C ", vm.TraceCut.Readout);

        TraceLineMatch? opened = null;
        vm.TraceCut.OpenLine = m => opened = m;
        await vm.TraceCut.OpenInLineCalculatorCommand.ExecuteAsync(null);
        Assert.Equal(2e-3, opened!.Values["L"], 9);

        vm.TraceCut.TurnCommand.Execute(null);
        Assert.Contains("W 2000 µm · L 800 µm", vm.TraceCut.Readout);
    }
}
