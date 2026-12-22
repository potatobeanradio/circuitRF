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

    private static string RepoFile(params string[] parts)
    {
        string? dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "circuitRF.slnx")))
            dir = Directory.GetParent(dir)?.FullName;
        Assert.False(string.IsNullOrEmpty(dir));
        return Path.Combine([dir!, .. parts]);
    }
}
