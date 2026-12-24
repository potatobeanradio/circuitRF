using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Schematic;
using CircuitRF.Design.Workspace;
using CircuitRF.Render;
using CircuitRF.Ui.Controls;
using CircuitRF.Ui.DataDisplay.Controls;
using CircuitRF.Ui.Filters;
using CircuitRF.Ui.Layout;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.Theming;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.Views.Content;
using CircuitRF.Ui.Views.Filters;

namespace CircuitRF.Ui.Diagnostics.Fixtures;

/// <summary>
/// The Filter Designer page's three figures, all of ONE filter: the example the tapped hairpin opens on, a three-pole
/// 0.1 dB Chebyshev bandpass from 2.3 to 2.5 GHz, on the shipped default board. The Designer after Polish, the schematic its own Place wrote,
/// and the layout Update Layout from Schematic drew from that — so the three cannot come to show different filters.
/// </summary>
public static class DocFilterFixtures
{
    private const string TappedHairpin = "Hairpin bandpass, tapped";

    private static readonly TimeSpan SettleTimeout = TimeSpan.FromMinutes(2);

    private static Technology Board() => ShippedTechnologies.Load(ShippedTechnologies.DefaultId);

    /// <summary>The Designer on the tapped hairpin's example, polished until every check passes.</summary>
    private static FilterDesignerViewModel Designed(SchematicViewModel schematic)
    {
        var vm = new FilterDesignerViewModel(schematic, SymbolKind.Mcrc, technology: Board());
        Wait(() => vm.Realising, "realised its opening specification");
        vm.F1 = "2.3 GHz";
        vm.F2 = "2.5 GHz";
        vm.Refresh();
        Wait(() => vm.Realising, "realised the example");
        vm.Selected = vm.Realisers.First(r => r.Name.StartsWith(TappedHairpin, StringComparison.Ordinal));
        Wait(() => vm.Realising, "realised the tapped hairpin");
        vm.Polish();
        Wait(() => vm.Work, "polished the tapped hairpin");
        if (vm.SpecRows.Concat(vm.MatrixRows).FirstOrDefault(m => m.Fail) is { } failed)
            throw new InvalidOperationException($"The Filter Designer's example misses a check: {failed.Name} {failed.Value} ({failed.Target}).");
        // The status says how long the polish took, and what it started from, which a second build in one run remembers.
        vm.Status = "";
        return vm;
    }

    /// <summary>Pumps until the task the view model holds NOW is done: the awaits resume on this thread, so blocking on one
    /// would deadlock. A figure of an unfinished filter would be wrong rather than worse, so the bound throws.</summary>
    private static void Wait(Func<Task> task, string what)
    {
        var until = DateTime.UtcNow + SettleTimeout;
        Dispatcher.UIThread.RunJobs();
        while (!task().IsCompleted)
        {
            if (DateTime.UtcNow > until) throw new InvalidOperationException($"The Filter Designer never {what}.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Dispatcher.UIThread.RunJobs();
    }

    public static FigureScene LineCalculator()
    {
        var vm = SynthesizedPair();
        return new FigureScene(DocPCellDesignerFixtures.WindowContent(new CircuitRF.Ui.Views.LineCalc.LineCalcWindow { DataContext = vm }, vm));
    }

    /// <summary>The electric and the magnetic field of the pair in <see cref="LineCalculator"/>.</summary>
    public static FigureScene LineCalculatorFields()
    {
        var vm = SynthesizedPair();
        var both = new Grid { ColumnDefinitions = new("*,*"), ColumnSpacing = 12, Margin = new(8) };
        foreach (int which in new[] { 1, 2 })
        {
            vm.FieldShown = vm.FieldChoices[which];
            Pump(vm.Settled);
            var one = new DockPanel
            {
                Children =
                {
                    new TextBlock { Text = vm.FieldShown.ToString(), FontWeight = Avalonia.Media.FontWeight.SemiBold, Margin = new(12, 0, 0, 4), [DockPanel.DockProperty] = Avalonia.Controls.Dock.Top },
                    new CircuitRF.Ui.Controls.LineCrossSectionCanvas { Section = vm.Section, Field = vm.FieldMap, FieldInDb = true, FieldArrows = true, FieldBands = 128 },
                },
            };
            Grid.SetColumn(one, which - 1);
            both.Children.Add(one);
        }
        return new FigureScene(both);
    }

    private static CircuitRF.Ui.LineCalc.LineCalcViewModel SynthesizedPair()
    {
        var vm = new CircuitRF.Ui.LineCalc.LineCalcViewModel
            { Element = CircuitRF.Design.Layout.Em.LineCalcElements.Of(CircuitRF.Design.Layout.Em.LineCalcPart.CoupledMicrostrip) };
        Pump(vm.SynthesizeCommand.ExecuteAsync(null));
        return vm;
    }

    /// <summary>Pumped rather than blocked: the work resumes on the UI thread.</summary>
    private static void Pump(Task work)
    {
        var until = DateTime.UtcNow.AddSeconds(60);
        while (!work.IsCompleted && DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }

    public static FigureScene Designer()
    {
        var vm = Designed(new SchematicViewModel(new SchematicEditModel()));

        // The window's content with the window's styles, as DocMatchFixtures.WholeWindow takes the Match Designer's.
        // The DataContext goes to the WINDOW first, which is what wires the plot.
        var content = DocPCellDesignerFixtures.WindowContent(new FilterDesignerWindow { DataContext = vm }, vm);

        return new FigureScene(content)
        {
            AfterLayout = root =>
            {
                var theme = ThemeService.CurrentVariant == ColorVariant.Dark ? RenderTheme.Dark : RenderTheme.Light;
                vm.PlotHost.Theme = theme;
                foreach (var plot in root.GetVisualDescendants().OfType<PlotControl>())
                {
                    plot.PlotTheme = theme;
                    plot.InvalidateVisual();
                }
            },
        };
    }

    private static SchematicEditModel Placed(string? schematicDir = null)
    {
        var model = new SchematicEditModel { SchematicDirectory = schematicDir };
        Designed(new SchematicViewModel(model)).Place();
        if (model.Components.Count == 0)
            throw new InvalidOperationException("The Filter Designer's Place put nothing on the sheet.");
        return model;
    }

    /// <summary>The sheet after Place, in the schematic editor.</summary>
    public static FigureScene PlacedSchematic()
    {
        var view = new SchematicView { DataContext = new SchematicDocument("Filter1", new SchematicViewModel(Placed())) };
        return new FigureScene(view)
        {
            AfterLayout = root =>
            {
                var canvas = root.GetVisualDescendants().OfType<SchematicCanvas>().First();
                canvas.ZoomToFit();
                canvas.InvalidateVisual();
            },
        };
    }

    /// <summary>The same part after Update Layout from Schematic, run on a workspace of its own in the temporary folder.</summary>
    public static FigureScene PlacedLayout()
    {
        string root = Directory.CreateTempSubdirectory("crf-doc-filter-").FullName;
        try
        {
            string schematicDir = Directory.CreateDirectory(Path.Combine(root, "Filter1", "schematic")).FullName;
            string layoutDir    = Directory.CreateDirectory(Path.Combine(root, "Filter1", "layout")).FullName;
            string techPath     = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "tech")).FullName, "board.ctech");
            var tech = Board();
            TechPersistence.SaveToFile(techPath, tech);
            WorkspacePersistence.SaveToFileAtomic(Path.Combine(root, ".cws"), new CwsFile { DefaultTechRef = "tech/board.ctech" });

            var view = new LayoutView { DisplayUnit = tech.DefaultDisplayUnit, SnapDbu = tech.DefaultSnapDbu };
            var command = SchematicToLayoutGenerator.Run(Placed(schematicDir), view, schematicDir, root, layoutDir, tech,
                                                         techPath, null).Command
                ?? throw new InvalidOperationException("Update Layout from Schematic drew nothing for the placed filter.");
            command.Execute();

            var vm = new LayoutEditorViewModel(view) { Technology = tech };
            vm.CurrentLayoutPath = Path.Combine(layoutDir, "Filter1.clay");
            // the canvas alone: the editor's banner would name the temporary workspace
            var (canvas, frame) = DocLayoutFixtures.FramedCanvas(new LayoutDocument("Filter1", vm), 900, 620, 0.04, 0.04);
            return new FigureScene(canvas)
            {
                AfterLayout = _ => frame(),
                Cleanup = () => { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); },   // disposed twice
            };
        }
        catch
        {
            Directory.Delete(root, recursive: true);
            throw;
        }
    }
}
