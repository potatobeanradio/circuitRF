// ================================================================
//  DragModifierTests.cs — on the Data Display canvas, as in the schematic: Shift keeps a drag to one
//  axis, and Alt leaves the selection where it is and drops a copy (DataDisplayViewModel.Duplicate.cs).
//  A copied marker whose name ends in a number continues that sequence.
// ================================================================

using Avalonia.Input;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using RfCore;
using Xunit;

namespace CircuitRF.Ui.Tests.DataDisplay;

public sealed class DragModifierTests
{
    private static (DataDisplayViewModel Display, PlotContainerViewModel Plot) OnePlot()
    {
        var display = new DataDisplayViewModel(new DataSourceLibraryViewModel(), addEmptyPlot: false);
        display.AddPlot(PlotType.Rect);
        var plot = display.Plots[0];
        plot.Left = 13; plot.Top = 7;
        display.SelectOnly(plot);
        display.RebaseEditHistory();   // the set-up is not an edit
        return (display, plot);
    }

    [Fact]
    public void Shift_KeepsAPlotDragToTheAxisItHasGoneFurtherAlong_AndLettingGoFreesIt()
    {
        var (display, plot) = OnePlot();
        display.BeginMoveOperation();
        plot.MoveSelected(30, 10, KeyModifiers.Shift);
        Assert.Equal((43.0, 7.0), (plot.Left, plot.Top));
        plot.MoveSelected(-5, 40, KeyModifiers.Shift);         // travel 25,50: now further down than across
        Assert.Equal((13.0, 57.0), (plot.Left, plot.Top));
        plot.MoveSelected(0, 0);                               // Shift let go: the whole travel
        Assert.Equal((38.0, 57.0), (plot.Left, plot.Top));
        display.EndMoveOperation();

        // On the grid the free axis snaps and the held one stays exactly where it was, off the grid as it is.
        display.CanvasGrid = CanvasGrid.Coarse;
        display.BeginMoveOperation();
        plot.MoveSelected(30, 4, KeyModifiers.Shift);
        Assert.Equal((80.0, 57.0), (plot.Left, plot.Top));
    }

    [Fact]
    public async Task Alt_LeavesThePlotAndDropsACopy_OneUndoStep()
    {
        var (display, plot) = OnePlot();
        var top = display.UndoRedo.Top;

        display.BeginMoveFromPlot(plot);
        plot.MoveSelected(40, 20);
        Assert.Equal((53.0, 27.0), (plot.Left, plot.Top));
        plot.MoveSelected(10, 0, KeyModifiers.Alt);            // Alt partway through: the original goes back
        Assert.True(plot.DuplicateDragArmed);
        Assert.Equal((13.0, 7.0), (plot.Left, plot.Top));
        Assert.Single(display.DuplicateGhostRects());
        display.EndMoveOperation();
        await display.LastDuplicate!;

        Assert.False(display.DuplicateDragArmed);
        Assert.Equal(2, display.Plots.Count);
        var copy = display.Plots[1];
        Assert.Equal((13.0, 7.0), (plot.Left, plot.Top));
        Assert.Equal((63.0, 27.0), (copy.Left, copy.Top));
        Assert.True(copy.IsSelected);
        Assert.False(plot.IsSelected);

        display.UndoRedo.Undo();
        Assert.Same(plot, Assert.Single(display.Plots));
        Assert.Same(top, display.UndoRedo.Top);
    }

    [Fact]
    public async Task Alt_DuplicatesAControlUnderANameOfItsOwn_AndADropWhereItStartedCopiesNothing()
    {
        var display = new DataDisplayViewModel(new DataSourceLibraryViewModel(), addEmptyPlot: false);
        var button = display.AddButton();
        button.Left = 10; button.Top = 10;
        display.SelectOnly(button);

        display.BeginMoveFromControl(button);
        display.MoveSelected(20, 0, null, KeyModifiers.Alt);
        display.MoveSelected(-20, 0, null, KeyModifiers.Alt);
        display.EndMoveOperation();
        Assert.Null(display.LastDuplicate);
        Assert.Single(display.Controls);

        display.BeginMoveFromControl(button);
        display.MoveSelected(25, 35, null, KeyModifiers.Alt);
        Assert.Equal((10.0, 10.0), (button.Left, button.Top));
        display.EndMoveOperation();
        await display.LastDuplicate!;

        Assert.Equal(2, display.Controls.Count);
        var copy = display.Controls[1];
        Assert.Equal((35.0, 45.0), (copy.Left, copy.Top));
        Assert.NotEqual(button.Model.Name, copy.Model.Name);
        Assert.NotEqual(button.Model.Id, copy.Model.Id);
        Assert.True(copy.IsSelected);
    }

    [Fact]
    public void Shift_KeepsAFloatingLegendDragToOneAxis()
    {
        var (display, plot) = OnePlot();
        var t = new Trace(new SNP([1e9, 2e9], 2), MatrixType.S, 1, 0, DependentVarFormat.Db);
        t.BuildPath(PlotType.Rect, FreqUnit.GHz);
        plot.PlotVM.Plot.Traces.Add(t);
        plot.Inspector.Legend = LegendPlacement.Inside;

        display.LiftLegend(plot, 700, 50, new Avalonia.Point(0, 0));
        display.UpdateInfoBoxGroupDrag(new Avalonia.Point(40, 15), ortho: true);
        display.EndInfoBoxGroupDrag();

        var box = Assert.Single(display.LegendBoxes);
        Assert.Equal((740.0, 50.0), (box.LogicalLeft, box.LogicalTop));
    }

    [Theory]
    [InlineData("m1", "m1,m2", "m3")]
    [InlineData("m2", "m1,m2,m3", "m4")]
    [InlineData("m1", "m1,m7", "m8")]
    [InlineData("Peak2", "Peak2,m5", "Peak3")]
    [InlineData("m09", "m09", "m10")]
    [InlineData("m01", "m01,m02", "m03")]
    [InlineData("Peak", "Peak", "Peak_2")]
    public void ACopiedMarker_EndingInANumber_TakesTheNextOneInItsSequence(string name, string used, string expected)
    {
        var taken = new HashSet<string>(used.Split(','), StringComparer.Ordinal);
        Assert.Equal(expected, DataDisplayViewModel.NextFreeMarkerName(name, taken));
        Assert.Contains(expected, taken);
    }
}
