using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CircuitRF.Core.Design;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.Views.Analyses;

/// <summary>
/// LP-1 — the loadpull (<c>--analysis-body lp</c>) or pursuit (<c>lpp</c>) analysis body as the analysis dialog hosts it,
/// its Advanced section open so the grid-points-at-once spinner is seen, set to 4. brief TRN-7 R-trn7-7 — the transient body of a
/// bench that says Solver=ngspice, with discovery stubbed to find none (<c>tran-ngspice-missing</c>: the choice greyed, the note
/// beneath) or ngspice 47 (<c>tran-ngspice-found</c>). brief MTR-3 — the transient body over a schematic with a 2.4 GHz MOD_Source,
/// Store=rf (<c>tran-store-rf</c>: the RF-rate warning) or auto (<c>tran-store-auto</c>: the warning's row empty).
/// </summary>
static class AnalysisBodySnapshot
{
    public static int Run(string kind, string output, double width, double height)
    {
        var model = new SchematicEditModel();
        if (kind.StartsWith("tran-ngspice-", StringComparison.Ordinal))
            return Tran(kind == "tran-ngspice-found", output, width, height);
        if (kind.StartsWith("solver-", StringComparison.Ordinal))
            return Solvers(kind["solver-".Length..], output, width, height);
        if (kind.StartsWith("tran-store-", StringComparison.Ordinal))
            return TranStore(kind == "tran-store-rf", output, width, height);
        Control view = kind == "hb"   // brief R-hbv-1: the Advanced section's Voltage tolerance row
            ? new HbBodyView { DataContext = HbBodyViewModel.FromAnalysis(new HarmonicBalanceAnalysis("HB1") { ToneExpr = "2", ToneUnit = "GHz" }, model) }
            : kind == "lpp"
            ? new LppBodyView { DataContext = LppBodyViewModel.FromAnalysis(new LoadpullPursuitAnalysis("LPP1") { WorkersExpr = "4" }, model) }
            : new LpBodyView { DataContext = LpBodyViewModel.FromAnalysis(new LoadpullAnalysis("LP1") { GridPath = "load_grid.gam", WorkersExpr = "4" }, model) };
        var window = new Window { Width = width, Height = height, Title = "Analysis", Content = view };
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
        window.Show();
        void Settle()
        {
            for (int k = 0; k < 8; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
        }
        Settle();
        foreach (var e in view.GetVisualDescendants().OfType<Expander>()) e.IsExpanded = true;
        Settle();
        // The Advanced section is the body's last: scroll to it.
        foreach (var s in view.GetVisualDescendants().OfType<ScrollViewer>().Take(1)) s.Offset = new Vector(0, s.Extent.Height);
        Settle();
        window.CaptureRenderedFrame()!.Save(output);
        Console.WriteLine($"wrote {output}");
        return 0;
    }

    private static int TranStore(bool rf, string output, double width, double height)
    {
        NgspiceAvailability.Set(null);
        var model = new SchematicEditModel();
        var src = new EditableComponent { InstanceName = "S1", Symbol = SymbolKind.ModSource };
        src.Parameters.Add(new EditableParameter { Name = "Fc", Expression = "2.4", Unit = "GHz" });
        model.Components.Add(src);
        var view = new TranBodyView
        {
            DataContext = TranBodyViewModel.FromAnalysis(new TransientAnalysis("TR1")
            {
                StopExpr = "10u", Store = rf ? TransientAnalysis.StoreRf : TransientAnalysis.StoreAuto,
            }).UseSchematic(model),
        };
        var window = new Window { Width = width, Height = height, Title = "Analysis", Content = view };
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
        window.Show();
        for (int k = 0; k < 8; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
        window.CaptureRenderedFrame()!.Save(output);
        Console.WriteLine($"wrote {output}");
        return 0;
    }

    /// <summary>
    /// brief VCK-3 R-vck3-2 — the DC, S-parameter and transient cards one above the other, with discovery stubbed: <c>none</c> finds no
    /// solver (no Solver row anywhere, nothing moved), <c>found</c> finds VACASK (the row on all three, ngspice too on the transient
    /// card's), <c>missing</c> has each card's bench name VACASK with none found (the row greyed, the note beneath), and <c>ngspice</c> switches each
    /// open card to VACASK and then to ngspice, printing what the Touchstone row holds after each.
    /// </summary>
    private static int Solvers(string state, string output, double width, double height)
    {
        NgspiceAvailability.Set(null);
        bool both = state is "found" or "ngspice";
        VacaskAvailability.Set(both ? new CircuitRF.Engine.Vacask.VacaskProgram("/Users/me/.circuitRF/solvers/vacask/0.3.4/prefix/bin/vacask", "0.3.4", null) : null);
        if (both) NgspiceAvailability.Set(new CircuitRF.Engine.Transient.NgspiceProgram("/usr/local/bin/ngspice", "47"));
        string solver = state == "missing" ? Analysis.SolverVacask : Analysis.SolverNative;
        var model = new SchematicEditModel();
        var dc = new SolverRowViewModel(Analysis.SolverNgspice, Analysis.SolverVacask) { ReadsTouchstone = true, Selected = solver };
        var sp = SpBodyViewModel.FromAnalysis(new SParameterAnalysis("SP1", new FrequencySpec("1", "6", 11, SweepKind.Linear, "GHz", "GHz")) { Solver = solver }, model);
        var tran = TranBodyViewModel.FromAnalysis(new TransientAnalysis("TR1") { StopExpr = "2u", StepExpr = "1n", Solver = solver });
        Border Card(string title, Control body) => new()
        {
            Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 8), CornerRadius = new CornerRadius(6),
            Child = new StackPanel { Spacing = 4, Children = { new TextBlock { Text = title, FontWeight = Avalonia.Media.FontWeight.SemiBold, FontSize = 12 }, body } },
        };
        var panel = new StackPanel
        {
            Margin = new Thickness(8),
            Children =
            {
                Card("DC", new SolverRowView { DataContext = dc }),
                Card("S-parameters", new SpBodyView { DataContext = sp }),
                Card("Transient", new TranBodyView { DataContext = tran }),
            },
        };
        var window = new Window { Width = width, Height = height, Title = "Analysis", Content = new ScrollViewer { Content = panel } };
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
        window.Show();
        for (int k = 0; k < 8; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
        if (state == "ngspice")
        {
            void Settle() { for (int k = 0; k < 8; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); } }
            foreach (var e in panel.GetVisualDescendants().OfType<Expander>()) e.IsExpanded = true;
            Settle();
            foreach (string next in new[] { Analysis.SolverNgspice, Analysis.SolverVacask, Analysis.SolverNgspice })
            {
                foreach (var row in new[] { dc, sp.SolverRow, tran.SolverRow }) row.Selected = next;
                Settle();
                foreach (var row in panel.GetVisualDescendants().OfType<TouchstoneRowView>().Where(r => r.IsEffectivelyVisible))
                    Console.WriteLine($"{next}: Touchstone shows {row.GetVisualDescendants().OfType<ComboBox>().First().SelectedItem ?? "(blank)"}, "
                                    + $"written SnpAs='{((SolverRowViewModel)row.DataContext!).SnpAsKey}'");
            }
        }
        window.CaptureRenderedFrame()!.Save(output);
        Console.WriteLine($"wrote {output}");
        return 0;
    }

    private static int Tran(bool found, string output, double width, double height)
    {
        NgspiceAvailability.Set(found ? new CircuitRF.Engine.Transient.NgspiceProgram("/usr/local/bin/ngspice", "47") : null);
        var view = new TranBodyView
        {
            DataContext = TranBodyViewModel.FromAnalysis(new TransientAnalysis("TR1") { StopExpr = "2u", StepExpr = "1n", Solver = TransientAnalysis.SolverNgspice }),
        };
        var window = new Window { Width = width, Height = height, Title = "Analysis", Content = view };
        window.Bind(Window.BackgroundProperty, window.GetResourceObservable("SystemControlBackgroundAltHighBrush"));
        window.Show();
        for (int k = 0; k < 8; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
        window.CaptureRenderedFrame()!.Save(output);
        Console.WriteLine($"wrote {output}");
        return 0;
    }
}
