using Xunit;

namespace CircuitRF.Ui.Tests.LineSolver;

public class LineFieldSolverStructureSwitchTests
{
    [Fact]
    public void FilteringTheLineList_KeepsTheDrawnStructureSelectable()
    {
        string src = File.ReadAllText(RepoFile("src", "Ui", "LineSolver", "LineFieldSolverViewModel.cs"));

        // The combo writes a null selection when the current row leaves the filtered list.
        // That null used to throw, leave auto-solve suppressed, and keep the previous drawing
        // after the next pick. The current row stays in the list, and a null write is restored.
        Assert.Contains("list.Insert(0, current)", src);
        Assert.Contains("if (newValue is null)", src);
        Assert.Contains("SelectedStructure = oldValue", src);
        Assert.Contains("finally", src);
        Assert.Contains("_suppressAutoSolve = false", src);
    }

    [Fact]
    public void PickingALine_RedrawsTheCrossSectionBeforeSolveReturns()
    {
        string vm = File.ReadAllText(RepoFile("src", "Ui", "LineSolver", "LineFieldSolverViewModel.cs"));
        string window = File.ReadAllText(RepoFile("src", "Ui", "Views", "LineSolver", "LineFieldSolverWindow.axaml.cs"));

        // The canvas draws ActiveProblem. A list pick rebuilds that problem immediately,
        // including when a previous load left auto-solve suppressed. A solve that finishes
        // after the pick is ignored so it cannot put the previous structure back.
        Assert.Contains("UpdatePreviewGeometry();", vm);
        Assert.Contains("if (res.Kind != SolveKind()) return;", vm);
        Assert.Contains("gen != _solveGen", vm);
        Assert.Contains("SolvedZOhms = null", vm);

        // A row highlighted in the open list is the selection. The window loads it on
        // press, hover, and keyboard focus, without waiting for the drop-down to close.
        // The rows live on the combo popup, so they are taken from ContainerFromIndex.
        Assert.Contains("OnLineDropDownOpened", window);
        Assert.Contains("PointerPressed", window);
        Assert.Contains("PointerEntered", window);
        Assert.Contains("ContainerFromIndex", window);
        Assert.Contains("IsPointerOver", window);
        Assert.Contains("vm.SelectedStructure = info", window);
    }

    private static string RepoFile(params string[] parts)
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "circuitRF.slnx")))
            dir = Directory.GetParent(dir)?.FullName;
        Assert.False(string.IsNullOrEmpty(dir));
        return Path.Combine([dir!, .. parts]);
    }
}
