// The designators of the parts inside a placed cell: drawn for a module of the board's own parts, not for a chip, and a switch on the placement.

using CircuitRF.Design.Cells;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.Interchange;
using CircuitRF.Design.Workspace;
using CircuitRF.Ui.Layout;
using Xunit;

namespace CircuitRF.Ui.Tests.Footprints;

public sealed class ChipDesignatorTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("crf-chip-designators-").FullName;

    public void Dispose() => Directory.Delete(_root, true);

    [Fact]
    public void TheDesignatorsInsideAChipAreOffUntilItsPlacementTurnsThemOn()
    {
        var (board, chip) = (ShippedTechnologies.Load("pcb-4layer_FR-4_62mil_1oz"), ShippedTechnologies.Load("mmic-GaAs_2LM_100um"));
        TechPersistence.SaveToFile(Path.Combine(_root, "board.ctech"), board);
        TechPersistence.SaveToFile(Path.Combine(_root, "chip.ctech"), chip);
        WorkspacePersistence.SaveToFile(Path.Combine(_root, ".cws"), new CwsFile { DefaultTechRef = "board.ctech" });

        LayoutInstance At(string cell, string name, long x) => new() { CellRef = "../../" + cell, X = x, SchematicId = name };
        LayoutView Cell(string name, string techRef, bool copper, params LayoutInstance[] placed)
        {
            var v = new LayoutView { TechRef = "../../" + techRef };
            if (copper) v.Shapes.Add(new RectShape { Layer = new(1, 0), X1 = 0, Y1 = 0, X2 = 500_000, Y2 = 500_000 });
            v.Instances.AddRange(placed);
            CellCreate.WriteLayoutView(CellFolder.CreateCellFolder(_root, name), name, v);
            return v;
        }
        Cell("Line", "chip.ctech", true);
        Cell("Pad", "board.ctech", true);
        Cell("Chip", "chip.ctech", false, At("Line", "ML1", 0));
        Cell("Module", "board.ctech", false, At("Pad", "R1", 0), At("Chip", "U9", 2_000_000));
        var view = Cell("Board", "board.ctech", false, At("Module", "X1", 0), At("Chip", "U1", 9_000_000));
        string dir = Path.Combine(_root, "Board");

        string[] Flat() => [.. LayoutDesignFlatten.Flatten(view, dir, board, null, null).Shapes.OfType<LabelShape>().Select(l => l.Text).Order()];
        string[] Gds() => [.. GdsiiExport.Analyze(dir, board, view.DbuPerMicron, view).Structures.SelectMany(s => s.Shapes).OfType<LabelShape>().Select(l => l.Text).Order()];
        Assert.Equal(["R1", "U1", "U9", "X1"], Flat());
        Assert.Equal(Flat(), Gds());

        var vm = new LayoutEditorViewModel(view, Path.Combine(dir, "layout", "Board.clay")) { Technology = board };
        vm.SelectInstance(1);
        Assert.False(vm.InnerDesignatorsShown(view.Instances[1]));
        vm.SetSelectedInstancesShowInnerRefDes(true);
        Assert.Equal(["ML1", "R1", "U1", "U9", "X1"], Flat());
        Assert.Equal(["R1", "U1", "U9", "X1"], Gds());   // the chip itself is not in the board's file

        // Back to what the cell gives is no value at all, so the file says nothing.
        vm.SetSelectedInstancesShowInnerRefDes(false);
        Assert.Null(view.Instances[1].ShowInnerRefDes);
        vm.SelectInstance(0);
        vm.SetSelectedInstancesShowInnerRefDes(false);
        Assert.Equal(["U1", "X1"], Flat());
        Assert.Equal(Flat(), Gds());
    }
}
