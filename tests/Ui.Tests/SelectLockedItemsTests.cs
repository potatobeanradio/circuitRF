using System.Linq;
using Avalonia.Input;
using CircuitRF.Design.Layout;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.WBond;
using CircuitRF.WBond;
using Xunit;

namespace CircuitRF.Ui.Tests;

/// <summary>Flips the process-wide <see cref="LockedSelection"/>, so it runs alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LockedSelectionCollection { public const string Name = "LockedSelection"; }

/// <summary>Edit ▸ Select Locked Items off: clicks, drag boxes and Select All skip locked shapes and wires.</summary>
[Collection(LockedSelectionCollection.Name)]
public class SelectLockedItemsTests
{
    [Fact]
    public void Off_ClicksDragBoxesAndSelectAll_SkipLockedShapesAndWires()
    {
        var model = new LayoutView { DbuPerMicron = 1000, DisplayUnit = LayoutUnit.Um, SnapDbu = 1000 };
        model.Shapes.Add(new RectShape { Layer = new LayerKey(1, 0), X1 = 0, Y1 = 0, X2 = 10_000, Y2 = 10_000, Locked = true });
        model.Shapes.Add(new RectShape { Layer = new LayerKey(1, 0), X1 = 20_000, Y1 = 0, X2 = 30_000, Y2 = 10_000 });
        var vm = new LayoutEditorViewModel(model) { ActiveTool = LayoutEditorViewModel.Tool.Select };

        var design = new WBondDesign();
        var array = new WireArray { Name = "G1" };
        for (int w = 0; w < 2; w++)
            array.Wires.Add(LoopShape.CreateSeedWire(Point3.Mils(0, w * 6, 4), Point3.Mils(100, w * 6, 1),
                                                     WBondUnits.ToNm(1.0, WBondUnit.Mil), "Gold",
                                                     loopHeightNm: WBondUnits.ToNm(20.0, WBondUnit.Mil)));
        array.Wires[0].Locked = true;
        design.Arrays.Add(array);
        var wires = new WBondViewModel(design);

        try
        {
            vm.SelectLockedItems = false;
            Assert.False(LockedSelection.Selectable);

            vm.OnPointerPressed(5000, 5000, KeyModifiers.None, 1, 40);   // on the locked shape: nothing under it
            vm.OnPointerReleased(5000, 5000, KeyModifiers.None);
            Assert.Empty(vm.SelectedIndices);

            vm.OnPointerPressed(-1000, -1000, KeyModifiers.None, 1, 40);  // a box over both
            vm.OnPointerMoved(31_000, 11_000, leftDown: true, KeyModifiers.None, 40);
            vm.OnPointerReleased(31_000, 11_000, KeyModifiers.None);
            Assert.Equal([1], vm.SelectedIndices);

            vm.SelectAllCommand.Execute(null);
            Assert.Equal([1], vm.SelectedIndices);

            Assert.Equal(1, wires.SelectAllWires());
            Assert.Equal([1], wires.Selection.Wires.Order());

            vm.SelectLockedItems = true;
            vm.SelectAllCommand.Execute(null);
            Assert.Equal([0, 1], vm.SelectedIndices.Order());
            Assert.Equal(2, wires.SelectAllWires());
        }
        finally { LockedSelection.Selectable = true; }
    }
}
