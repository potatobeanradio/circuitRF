using System;
using System.IO;
using System.Linq;
using Avalonia.Controls;
using CircuitRF.Core.Design;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.Views.Dialogs;

namespace CircuitRF.Ui.Diagnostics.Fixtures;

/// <summary>
/// The DPD analysis editor, on the shipped DPD example benches: <c>DPD/DPD_NR20</c> (one carrier) and
/// <c>DPD Two Carriers/DPD_2C400</c> (two carriers, multi-band), the tabs the DPD page shows.
/// </summary>
public static class DocDpdFixtures
{
    public static FigureScene Setup() => Editor("DPD", "DPD_NR20", 0);
    public static FigureScene Bands() => Editor("DPD Two Carriers", "DPD_2C400", 2);
    public static FigureScene Advanced() => Editor("DPD", "DPD_NR20", 4);

    private static FigureScene Editor(string folder, string cell, int tab)
    {
        string root = ExampleWorkspaces.ResolveRoot()
            ?? throw new InvalidOperationException("No examples/ tree beside the generator or above it, so the DPD figure has no document.");
        string csch = Path.Combine(root, folder, cell, "schematic", cell + ".csch");
        var (model, _, _) = SchematicPersistence.LoadFromFile(csch);
        model.SchematicDirectory = Path.GetDirectoryName(csch);
        var vm = new AnalysisEditorViewModel(model, model.Analyses.OfType<DpdAnalysis>().First());
        vm.DpdBody.SelectedTab = tab;
        var dialog = new AnalysisEditorDialog(vm, isEdit: true);
        var body = (Control)dialog.Content!;
        dialog.Content = null;
        body.DataContext = vm;
        return new FigureScene(body);
    }
}
