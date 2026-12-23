using Avalonia.Controls;
using CircuitRF.Design.Layout.Em.LineSolver;
using CircuitRF.Ui.LineSolver;
using CircuitRF.Ui.Views.LineSolver;

namespace CircuitRF.Ui.Diagnostics.Fixtures;

/// <summary>The Line Field Solver window on the coated microstrip it opens on, after its own solve.</summary>
public static class DocLineSolverFixtures
{
    public static FigureScene Window()
    {
        var vm = new LineFieldSolverViewModel(technology: null, initialKind: LineStructureKind.CoatedMicrostrip);
        var content = DocPCellDesignerFixtures.WindowContent(
            new LineFieldSolverWindow { DataContext = vm }, vm);
        return new FigureScene(content);
    }
}
