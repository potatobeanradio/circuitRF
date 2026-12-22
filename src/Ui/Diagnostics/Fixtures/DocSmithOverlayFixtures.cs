using System;
using System.IO;
using System.Linq;
using CircuitRF.Design.Schematic;
using CircuitRF.Render.DataDisplay;
using CircuitRF.Ui.DataDisplay.ViewModels;
using CircuitRF.Ui.DataDisplay;
using CircuitRF.Ui.Views.DataDisplay;

namespace CircuitRF.Ui.Diagnostics.Fixtures;

/// <summary>
/// The derived-metrics page's two Smith chart overlays, each on the solved S-parameters of a shipped example's amplifier:
/// the shaded unstable side of a load stability circle, and an available-gain map.
/// </summary>
public static class DocSmithOverlayFixtures
{
    private const double Side = 500;

    /// <summary>The amplifier of <b>Optimization ▸ StabilityAndGain</b> as drawn, before its optimizer stabilizes it: the load
    /// stability circles at four frequencies, with Shade unstable side on.</summary>
    public static FigureScene StabilityShade()
    {
        string run = Solve("StabilityShade", "Optimization", "StabilityAndGain",
                           "start=\"0.5\" startUnit=GHz stop=\"10\" stopUnit=GHz npts=96", "start=\"1\" startUnit=GHz stop=\"4\" stopUnit=GHz npts=4");
        var (vm, plot) = DocDataDisplayFixtures.PlotFor(run, PlotType.Smith, size: (Side, Side));
        var card = DocDataDisplayFixtures.Card(plot, 0);
        DocDataDisplayFixtures.PickSignal(card(), "Load Stability Circles");
        if (!card().ShowShadeRegion) throw new InvalidOperationException("The stability circle's card offers no Shade unstable side.");
        card().ShadeRegion = true;
        return Scene(vm, plot, "StabilityAndGain");
    }

    /// <summary>The low-noise amplifier of <b>Receiver Noise</b>: Ga over Γs, as the plot menu's Add Map draws it.</summary>
    public static FigureScene GainMap()
    {
        string run = Solve("GainMap", "Receiver Noise", "1 LNA Noise Match");
        var (vm, plot) = DocDataDisplayFixtures.PlotFor(run, PlotType.Smith, size: (Side, Side));
        string path = vm.Window.DataSourceLibrary.SelectedEntry?.FilePath
            ?? throw new InvalidOperationException("The amplifier's run was not loaded.");
        var network = new LibraryDataSources(vm.Window.DataSourceLibrary).NetworkFor(path)
            ?? throw new InvalidOperationException("The amplifier's run holds no two-port to map the gain of.");
        plot.Inspector.AddGammaMap(path, null, network, GammaMapMetric.AvailableGain);
        plot.Inspector.Traces[0].RemoveCommand.Execute(null);   // the S(1,1) trace the plot was seeded with
        return Scene(vm, plot, "1 LNA Noise Match");
    }

    private static FigureScene Scene(DataDisplayDocumentViewModel vm, PlotContainerViewModel plot, string title)
        => new(new DataDisplayView { DataContext = DocDataDisplayFixtures.Document(vm, title) })
            { AfterLayout = DocDataDisplayFixtures.CentredPlot(plot) };

    /// <summary>Solves a shipped example's schematic, its sweep replaced when asked: the text replaced must be there, so an
    /// example that changes stops the docs build rather than drawing another sweep.</summary>
    private static string Solve(string key, string workspace, string cell, string? sweep = null, string? with = null)
    {
        string examples = ExampleWorkspaces.ResolveRoot()
            ?? throw new InvalidOperationException("No examples/ tree beside the generator or above it, so the Smith overlay figures have no amplifier.");
        var (model, _, _) = SchematicPersistence.LoadFromFile(Path.Combine(examples, workspace, cell, "schematic", cell + ".csch"));
        var extracted = NetExtractor.Extract(model, cell);
        string cnl = CircuitRF.Core.Netlist.CnlWriter.Write(extracted.TestBench, extracted.Library, "for the user documentation");
        if (sweep is not null)
        {
            if (!cnl.Contains(sweep, StringComparison.Ordinal)) throw new InvalidOperationException($"'{cell}' no longer declares the sweep '{sweep}'.");
            cnl = cnl.Replace(sweep, with, StringComparison.Ordinal);
        }
        return DocRunData.RunNetlistText(key, cnl);
    }
}
