using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CircuitRF.Core.Design;
using CircuitRF.Design.Plugins;
using CircuitRF.Design.Workspace;
using CircuitRF.Engine;
using CircuitRF.Ui.Plugins;
using CircuitRF.Ui.Plugins.Views;
using CircuitRF.Ui.Schematic;
using CircuitRF.Ui.ViewModels;

namespace CircuitRF.Ui.Diagnostics.Fixtures;

/// <summary>
/// The VACASK page's cards (brief VCK-8). Discovery is pinned for the capture and put back afterwards, as the transient card's is: the Solver
/// row exists only while a solver is found, so a figure that asked the machine would measure the machine.
/// </summary>
public static class DocVacaskFixtures
{
    private static FigureScene Card(Func<Control> card, bool open)
    {
        var before = VacaskAvailability.Current;
        VacaskAvailability.Set(new CircuitRF.Engine.Vacask.VacaskProgram("/usr/local/bin/vacask", "0.3.4", "/usr/local/bin/openvaf-r"));
        return new FigureScene(card())
        {
            AfterLayout = root => { if (open) foreach (var e in root.GetVisualDescendants().OfType<Expander>()) e.IsExpanded = true; },
            Cleanup = () => VacaskAvailability.Set(before),
        };
    }

    /// <summary>The HB card with VACASK's shooting method: Solver, Method and TStab.</summary>
    public static FigureScene HbCard() => Card(() => new Views.Analyses.HbBodyView
    {
        DataContext = HbBodyViewModel.FromAnalysis(new HarmonicBalanceAnalysis("HB1")
        {
            ToneExpr = "2", ToneUnit = "GHz", Solver = Analysis.SolverVacask, Method = "shooting",
        }, new SchematicEditModel()),
    }, open: false);

    /// <summary>The AC card with VACASK, its More section open on Touchstone.</summary>
    public static FigureScene AcCard() => Card(() => new Views.Analyses.AcBodyView
    {
        DataContext = AcBodyViewModel.FromAnalysis(new AcAnalysis("AC1", new FrequencySpec("0.1", "10", 201, startUnit: "GHz", stopUnit: "GHz")) { Solver = Analysis.SolverVacask }, new SchematicEditModel()),
    }, open: true);
}

/// <summary>
/// The snp2le panel on a spiral inductor of the Model Composer example, its fit really run. Static in the catalog: it needs a clone of the
/// plugin's own repository (CRF_SNP2LE_PLUGIN) and a Python with snp2le (CRF_SNP2LE_PYTHON), which a docs build does not have.
/// </summary>
public static class DocSnp2leFixtures
{
    public static FigureScene Panel()
    {
        string workspace = Path.Combine(ExampleWorkspaces.ResolveRoot() ?? throw new InvalidOperationException("No examples/ tree beside the generator or above it."), "Model Composer");
        string folder = Environment.GetEnvironmentVariable("CRF_SNP2LE_PLUGIN") ?? "";
        if (!File.Exists(Path.Combine(folder, "plugin.json")))
            throw new InvalidOperationException("The snp2le panel's figure runs the plugin: set CRF_SNP2LE_PLUGIN to a clone of its repository, and CRF_SNP2LE_PYTHON to a Python that has snp2le.");
        var entry = PluginCatalog.Read(folder, PluginSource.Linked);
        var manifest = entry.Manifest ?? throw new InvalidOperationException(string.Join("\n", entry.Diagnostics));
        var layout = PluginLayoutReader.Read(manifest).Layout ?? throw new InvalidOperationException("The snp2le plugin's panel does not read.");

        string scratch = Path.Combine(Path.GetTempPath(), "crf-doc-snp2le-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(scratch);
        var controller = new PluginPanelController(manifest, () =>
        {
            var started = PluginSession.Start(entry, new PluginStartOptions
            {
                Trust = new PluginTrustStore([new KeyValuePair<string, bool>(entry.Directory, true)]),
                Policy = PluginPolicy.Resolve(null, null, _ => null),
                ScratchRoot = scratch, WorkspaceDir = workspace,
                Deadlines = new PluginDeadlines(TimeSpan.FromSeconds(20), Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan),
                Verbs = CircuitRF.Cli.PluginVerbs.Instance,
            });
            return started.Ok ? PluginOutcome<IPluginPanelSession>.Of(started.Value!) : PluginOutcome<IPluginPanelSession>.Fail(started.Failure!);
        }, new PluginPanelOptions
        {
            Context = new PluginParamContext(workspace),
            Initial = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["file"] = "passive-spiral/s/spiral_2.5t.s2p", ["mode"] = "Structure-specific", ["structure"] = "Inductor", ["f_ext"] = "3 GHz",
            },
            Post = a => Dispatcher.UIThread.Post(a),
        });
        var window = new PluginWindow(layout, controller, workspace, null);
        controller.Open();
        var clock = Stopwatch.StartNew();
        while (controller.State.Reply is null || controller.State.InFlight)
        {
            if (clock.Elapsed > TimeSpan.FromMinutes(2)) throw new InvalidOperationException("The snp2le plugin did not answer in two minutes.");
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(20);
        }
        Dispatcher.UIThread.RunJobs();
        var body = (Control)window.Content!;
        window.Content = null;
        return new FigureScene(body) { Cleanup = window.Close };
    }
}
