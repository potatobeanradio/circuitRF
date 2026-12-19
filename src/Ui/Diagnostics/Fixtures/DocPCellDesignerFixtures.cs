using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.VisualTree;
using CircuitRF.Design.Layout;
using CircuitRF.Design.Layout.PCells;
using CircuitRF.Design.PCellDesigner;
using CircuitRF.Design.Workspace;
using CircuitRF.Render;
using CircuitRF.Ui.Layout;
using CircuitRF.Design.PCellDesigner.Operations;
using CircuitRF.Ui.Controls;
using CircuitRF.Ui.DataDisplay.Controls;
using CircuitRF.Ui.PCellDesigner;
using CircuitRF.Ui.Theming;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.Views.PCellDesigner;

namespace CircuitRF.Ui.Diagnostics.Fixtures;

/// <summary>
/// The PCell Designer page's figures, every one drawn from a copy of the shipped <b>PCell Designer</b> example, so a
/// reader who opens the example sees the same cells. The copy is temporary: planning a cell writes generated cells.
/// </summary>
public static class DocPCellDesignerFixtures
{
    private const string Example = "PCell Designer";

    public static FigureScene PadTee()           => Cell("PadTee");
    public static FigureScene PadTeeDimensions() => Cell("PadTee", dimensions: true);
    public static FigureScene PadTeeSubtract()   => Cell("PadTee", shape: CutTool);
    public static FigureScene Wilkinson3()       => Cell("Wilkinson3");
    public static FigureScene Wilkinson3Sym()    => Cell("Wilkinson3Sym");
    public static FigureScene Spurline()         => Cell("Spurline");
    public static FigureScene DualModePatch()    => Cell("DualModePatch");
    public static FigureScene Slotline()         => Cell("Slotline");

    private static FigureScene Cell(string name, bool dimensions = false, Action<PCellDesignerViewModel, string>? shape = null) => OnCopy(ws =>
    {
        string cellDir = Path.Combine(ws, name);
        // the setting is a preference, so every figure states it rather than taking the last one's
        var vm = new PCellDesignerViewModel(cellDir, ws) { ShowDimensions = dimensions };
        DocDataDisplayFixtures.Await(vm.DesignAsync(0));
        if (shape is not null)
        {
            shape(vm, Path.Combine(cellDir, "layout"));
            DocDataDisplayFixtures.Await(vm.DesignAsync(0));
        }
        if (vm.Layout is null) throw new InvalidOperationException($"The PCell Designer drew nothing for '{name}': {vm.Status}");

        var content = WindowContent(new PCellDesignerWindow { DataContext = vm }, vm);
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
                foreach (var canvas in root.GetVisualDescendants().OfType<LayoutCanvas>()) canvas.ZoomToFit();
            },
        };
    });

    /// <summary>A square tool over the lower edge of TL3, subtracted from it: what Draw MSHAPE, Make tool and Subtract do.</summary>
    private static void CutTool(PCellDesignerViewModel vm, string layoutDir)
    {
        var line = CellHierarchy.InstanceBbox(vm.Layout!.Instances.Single(i => i.SchematicId == "TL3"), layoutDir);
        long cx = (line.MinX + line.MaxX) / 2, half = (line.MaxY - line.MinY) / 4;
        var before = vm.Schematic.Components.Select(c => c.InstanceName).ToHashSet();
        Must(vm.DrawShape([(cx - half, line.MinY - half), (cx + half, line.MinY - half), (cx + half, line.MinY + half), (cx - half, line.MinY + half)], 0));
        string tool = vm.Schematic.Components.Single(c => !before.Contains(c.InstanceName)).InstanceName;
        DocDataDisplayFixtures.Await(vm.DesignAsync(0));

        Select(tool);
        Must(vm.MakeTool());
        Select("TL3", tool);
        Must(vm.AddOperation(PCellOperationKind.Subtract));
        vm.Selection.Clear();

        void Select(params string[] parts)
        {
            vm.Selection.Clear();
            foreach (string p in parts) vm.Selection.Add(p);
        }
        void Must(bool done)
        {
            if (!done) throw new InvalidOperationException("The PCell Designer's Subtract figure could not be made: " + vm.Status);
        }
    }

    /// <summary>The example's Bench, two PadTee cells at different pad lengths, as Update Layout from Schematic left it.</summary>
    public static FigureScene BenchLayout() => OnCopy(ws =>
    {
        string path = Path.Combine(ws, "Bench", "layout", "Bench.clay");
        var tech = TechPersistence.LoadFromFile(Path.Combine(ws, "tech", "microstrip-0508.ctech"));
        var view = LayoutPersistence.LoadFromFile(path);
        // the example ships without the cells its layouts place; opening the workspace rebuilds them, and so does this
        using (DesignedPCellResolver.Register(ws))
            GeneratedCellsLifecycle.Regenerate(ws, view, _ => tech,
                m => throw new InvalidOperationException("The Bench figure's cells could not be rebuilt: " + m), path);
        var vm = new LayoutEditorViewModel(view)
        {
            Technology = tech,
            CurrentLayoutPath = path,
        };
        var canvas = new LayoutCanvas { ViewModel = vm, ClipToBounds = true };
        return new FigureScene(canvas) { AfterLayout = _ => canvas.ZoomToFit() };
    });

    /// <summary>A window's content with the window's own styles and resources, for a figure that frames it itself. Give the
    /// window its DataContext first: that is what wires its plot and canvas.</summary>
    internal static Control WindowContent(Window window, object dataContext)
    {
        var content = window.Content as Control
            ?? throw new InvalidOperationException($"{window.GetType().Name} has no content control to capture.");
        var styles = window.Styles.ToList();
        window.Content = null;
        window.Styles.Clear();
        foreach (var style in styles) content.Styles.Add(style);
        foreach (var kv in window.Resources) content.Resources[kv.Key] = kv.Value;
        content.DataContext = dataContext;
        return content;
    }

    /// <summary>Builds a scene on a fresh copy of the example's workspace and deletes the copy with it.</summary>
    private static FigureScene OnCopy(Func<string, FigureScene> build)
    {
        string examples = ExampleWorkspaces.ResolveRoot()
            ?? throw new InvalidOperationException("No examples/ tree beside the generator or above it, so the PCell Designer figures have no cells.");
        string root = Directory.CreateTempSubdirectory("crf-doc-pcell-").FullName;
        void Delete() { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }   // a scene is disposed twice
        try
        {
            string ws = Path.Combine(root, Example);
            Copy(Path.Combine(examples, Example), ws);
            var scene = build(ws);
            return new FigureScene(scene.Content) { AfterLayout = scene.AfterLayout, Cleanup = Delete };
        }
        catch
        {
            Delete();
            throw;
        }

        static void Copy(string from, string to)
        {
            Directory.CreateDirectory(to);
            foreach (string f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
            foreach (string d in Directory.GetDirectories(from))
                if (Path.GetFileName(d) != "results") Copy(d, Path.Combine(to, Path.GetFileName(d)));
        }
    }
}
