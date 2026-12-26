using System.Linq;
using CircuitRF.Design.Layout;
using CircuitRF.Ui.Layout;

namespace CircuitRF.Ui.Tests.Layout;

// The right-click menu's Layer and Copy to Layer: which shapes they act on, and what a layer change carries with it.
public class LayoutShapeLayerMenuTests
{
    private static readonly LayerKey Top = new(1, 0), Ground = new(2, 0), Drill = new(3, 0);

    private static (LayoutEditorViewModel Vm, LayoutView Model) Editor(params LayoutShape[] shapes)
    {
        var tech = new Technology { Name = "T" };
        foreach (var (key, name) in new[] { (Top, "Top"), (Ground, "Ground"), (Drill, "Drill") })
            tech.Layers.Add(new LayerDef { Key = key, Name = name, Visible = true, Selectable = true });
        tech.Stackup.Layers.Add(new StackupLayer { Name = "V", Kind = StackupKind.Via, DrawingLayers = [Drill] });
        var model = new LayoutView { DbuPerMicron = 1000, SnapDbu = 1000 };
        model.Shapes.AddRange(shapes);
        return (new LayoutEditorViewModel(model) { Technology = tech, ActiveTool = LayoutEditorViewModel.Tool.Select }, model);
    }

    private static RectShape Rect(long x, LayerKey? layer = null)
        => new() { Layer = layer ?? Top, X1 = x, Y1 = 0, X2 = x + 1_000, Y2 = 1_000 };

    private static LabelShape Port(long x) => new() { Layer = Top, PortLayer = Top, X = x, Y = 500, Text = "P1", IsPort = true };

    [Fact]
    public void Copy_TakesEveryShape_InPlace_AsOneUndoStep_WithoutPortsOrVias()
    {
        var (vm, model) = Editor(Rect(0), Rect(5_000), Port(0), new ViaShape { Layer = Drill, X = 500, Y = 500, PadSize = 400, DrillSize = 200 });

        vm.CopyShapesToLayer([0, 1, 2, 3], Ground);

        Assert.Equal(6, model.Shapes.Count);
        Assert.All(model.Shapes.Skip(4), s => Assert.Equal(Ground, s.Layer));
        Assert.Equal([0L, 5_000L], model.Shapes.Skip(4).Cast<RectShape>().Select(r => r.X1));
        Assert.Equal(Top, model.Shapes[0].Layer);
        Assert.Equal([4, 5], vm.SelectedIndices);

        vm.UndoRedo.Undo();
        Assert.Equal(4, model.Shapes.Count);
    }

    [Fact]
    public void Move_TakesThePortOnTheMetalWithIt_AndUndoPutsBothBack()
    {
        var port = Port(0);
        var (vm, model) = Editor(Rect(0), port);

        vm.MoveShapesToLayer([0, 1], Ground);
        Assert.Equal((Ground, Ground, Ground), (model.Shapes[0].Layer, port.Layer, port.PortLayer!.Value));

        vm.UndoRedo.Undo();
        Assert.Equal((Top, Top, Top), (model.Shapes[0].Layer, port.Layer, port.PortLayer!.Value));
    }

    [Fact]
    public void ThePropertiesLayerBox_FollowsAMoveFromTheMenu_AndItsUndo()
    {
        var (vm, _) = Editor(Rect(0), Rect(5_000, Ground));
        var panel = new CircuitRF.Ui.ViewModels.LayoutShapePropertiesViewModel();
        panel.SetContext(vm);
        vm.SelectAllCommand.Execute(null);
        Assert.Null(panel.SelectedLayerItem);   // on two layers

        vm.MoveShapesToLayer([0, 1], Ground);
        Assert.Equal(Ground, panel.SelectedLayerItem?.Key);

        vm.UndoRedo.Undo();
        Assert.Null(panel.SelectedLayerItem);
        vm.UndoRedo.Redo();
        Assert.Equal(Ground, panel.SelectedLayerItem?.Key);
    }

    [Fact]
    public void TheMenuActsOnTheSelection_ElseOnTheShapeUnderThePointer_AndNeverOnAPlaneUnderASelectedPart()
    {
        var plane = new RectShape { Layer = Ground, X1 = -9_000, Y1 = -9_000, X2 = 9_000, Y2 = 9_000 };
        var (vm, model) = Editor(plane, Rect(0), Rect(5_000));
        model.Instances.Add(new LayoutInstance { CellRef = "none", X = -5_000, Y = -5_000 });

        Assert.Equal([0], vm.LayerMenuShapes(-7_000, -7_000, 40));   // nothing selected: what a click there picks

        vm.OnPointerPressed(500, 500, default, 1, 40);
        vm.OnPointerReleased(500, 500, default);
        int picked = Assert.Single(vm.SelectedIndices);
        Assert.Equal([picked], vm.LayerMenuShapes(-7_000, -7_000, 40));   // the selection, wherever the press lands

        vm.SelectAllCommand.Execute(null);
        Assert.Single(vm.SelectedInstanceIndices);
        Assert.Equal([0, 1, 2], vm.LayerMenuShapes(500, 500, 40).Order());   // shapes and a part: the shapes

        vm.SelectInstance(0);
        Assert.Empty(vm.LayerMenuShapes(-7_000, -7_000, 40));
    }

    [Fact]
    public void CopyToAHiddenLayer_KeepsTheOriginalSelected()
    {
        var (vm, model) = Editor(Rect(0));
        vm.OnPointerPressed(500, 500, default, 1, 40);
        vm.OnPointerReleased(500, 500, default);
        vm.SetLayerVisible(Ground, false);

        vm.CopyShapesToLayer([0], Ground);

        Assert.Equal(2, model.Shapes.Count);
        Assert.Equal([0], vm.SelectedIndices);
    }

    [Fact]
    public void AViaIsOfferedOnlyViaLayers()
    {
        var (vm, _) = Editor(new ViaShape { Layer = Drill, X = 0, Y = 0, PadSize = 400, DrillSize = 200 });
        var rows = vm.ShapeLayerChoices([0]);
        Assert.DoesNotContain(rows, r => r.Move.CanExecute || r.Copy.CanExecute);
        Assert.Equal("Drill", Assert.Single(rows, r => r.Holds).Layer.Name);
    }
}
