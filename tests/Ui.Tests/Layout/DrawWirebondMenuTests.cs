using CircuitRF.Ui.Layout;
using Xunit;

namespace CircuitRF.Ui.Tests.Layout;

/// <summary>Design ▸ Draw Wirebond arms the wire tool on any layout, giving one with no wires a wire layer, and edits nothing.</summary>
public sealed class DrawWirebondMenuTests
{
    [Fact]
    public void OnALayoutWithNoWires_ItArmsTheWireTool_AndLeavesTheLayoutClean()
    {
        var vm = new LayoutEditorViewModel(new LayoutView(), Path.Combine(Path.GetTempPath(), "crf-draw-wirebond", "a.clay"))
            { ActiveTool = LayoutEditorViewModel.Tool.Rect };
        Assert.Null(vm.WireEditor);

        vm.ArmWireDraw();

        Assert.NotNull(vm.WireEditor);
        Assert.True(vm.WireDrawArmed);
        Assert.Equal(LayoutEditorViewModel.Tool.Select, vm.ActiveTool);
        Assert.False(vm.IsDirty);

        // A wire drawn makes it need saving; undoing it leaves it clean again, and redoing needs saving again.
        Assert.True(vm.WireEditor!.AddWire(new CircuitRF.WBond.Point3(0, 0, 0), new CircuitRF.WBond.Point3(300_000, 0, 0),
                                           25_400, "Gold", loopHeightNm: 150_000) >= 0);
        Assert.True(vm.IsDirty);
        vm.UndoLast();
        Assert.Empty(vm.WireEditor.Design.AllWires());
        Assert.False(vm.IsDirty);
        vm.RedoLast();
        Assert.True(vm.IsDirty);
    }

    /// <summary>A wBond dropped from the palette onto a layout with no wires is one undo step back to a clean layout.</summary>
    [Fact]
    public void AFirstWBondDrop_UndoesToACleanLayout()
    {
        var vm = new LayoutEditorViewModel(new LayoutView(), Path.Combine(Path.GetTempPath(), "crf-draw-wirebond", "b.clay"));
        Assert.True(vm.CommitWBondDrop(0, 0));
        Assert.NotEmpty(vm.WireEditor!.Design.AllWires());
        Assert.True(vm.IsDirty);
        vm.UndoLast();
        Assert.Empty(vm.WireEditor.Design.AllWires());
        Assert.False(vm.IsDirty);
    }
}
