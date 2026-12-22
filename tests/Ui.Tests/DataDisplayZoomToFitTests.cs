using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.ViewModels;
using Xunit;

namespace CircuitRF.Ui.Tests;

public sealed class DataDisplayZoomToFitTests
{
    /// <summary>View ▸ Zoom to Fit on an active Data Display is its toolbar's Fit All; it answered "no document is focused".</summary>
    [Fact]
    public void ViewZoomToFit_OnAnActiveDataDisplay_FitsIt()
    {
        var vm = new DataDisplayDocumentViewModel();
        var doc = new DataDisplayDocument("d", vm);
        var ws = new WorkspaceViewModel();
        var dock = ws.Factory.DocumentDock!;
        dock.VisibleDockables!.Add(doc);
        dock.ActiveDockable = doc;
        var display = vm.Window.DataDisplay!;
        display.ViewOffsetX = 5000;                       // the one plot it opens with is out of sight
        ws.ZoomToFitCommand.Execute(null);
        var plot = Assert.Single(display.Plots);
        Assert.Equal(400, (plot.Left + plot.Width / 2) * display.ZoomLevel + display.ViewOffsetX, 6);      // the middle of the 800-wide canvas a display has with no window
    }
}
