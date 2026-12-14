using System.Reflection;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CircuitRF.Design.Schematic;
using CircuitRF.Ui.Filters;
using CircuitRF.Ui.Views.Filters;

/// <summary>
/// The Filter Designer window over an empty schematic (<c>--filter-designer any|mlad|mcrc|mcla</c>), its responses computed before the
/// capture; <c>--size</c>, <c>--fd-left</c> and <c>--fd-bottom</c> show how the panes clip when small. <c>--fd-busy</c> captures it as it looks while a realisation computes:
/// the bar beside "Realisers" shown (the headless platform never fires the bar's delay timer, so it is elapsed here by hand).
/// <c>--fd-em</c> captures the five-pole tapped hairpin after Run Planar EM: the EM overlay and the metrics read from it.
/// <c>--fd-tips</c> opens the Family list, prints each item's tooltip, and shows the selected family's (or MCRC's) open.
/// It opens as the window opens it, Polish on open included; <c>CRF_FD_PICK=&lt;name prefix&gt;</c> then picks that realiser,
/// which loads its example and polishes it. <c>CRF_FD_SURVEY=1</c> selects every realiser that builds the
/// specification in turn and prints its failing checks; <c>CRF_FD_SPECS="order,f1,f2,ripple;…"</c> repeats that per
/// specification, <c>CRF_FD_FAMILY</c> narrows the list and <c>CRF_FD_POLISH=1</c> polishes each where it can.
/// </summary>
static class FilterDesignerSnapshot
{
    public static int Run(string family, bool busy, bool em, double? left, double? bottom, string output, double width, double height,
                          bool tips = false)
    {
        SymbolKind? kind = family switch { "mlad" => SymbolKind.Mlad, "mcrc" => SymbolKind.Mcrc, "mcla" => SymbolKind.Mcla, _ => null };
        // the shipped board's stack, as Tools ▸ Filter Designer… in a workspace on it gives the substrate
        var vm = new FilterDesignerViewModel(new CircuitRF.Ui.ViewModels.SchematicViewModel(new SchematicEditModel()), kind,
            technology: Environment.GetEnvironmentVariable("CRF_FD_TECH") == "none" ? null
                : CircuitRF.Design.Layout.ShippedTechnologies.Load(CircuitRF.Design.Layout.ShippedTechnologies.DefaultId),
            polishOnOpen: true);
        // the responses come back through the dispatcher (the await resumes on the UI thread): pumped, never blocked on
        // the opening's own Polish (PolishOnOpen) included
        // CRF_FD_MIDPOLISH=1: the picture while the opening's own Polish still runs
        bool midPolish = Environment.GetEnvironmentVariable("CRF_FD_MIDPOLISH") == "1";
        void Drain()
        {
            while (!vm.Realising.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
            Dispatcher.UIThread.RunJobs();
            while (!vm.Work.IsCompleted && !midPolish) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
            Dispatcher.UIThread.RunJobs();
        }
        Drain();
        // CRF_FD_PICK=<name prefix>: that realiser picked on the opening's specification, which loads its example
        if (Environment.GetEnvironmentVariable("CRF_FD_PICK") is { Length: > 0 } pick)
        {
            vm.Selected = vm.Realisers.First(r => r.Name.StartsWith(pick, StringComparison.Ordinal));
            while (!vm.Picking.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(5); }
            Drain();
            Console.WriteLine($"{vm.Selected?.Name}: {vm.Order}-pole {vm.F1} to {vm.F2}; {vm.Status} | {vm.MetricsNote}");
        }
        if (em)
        {
            vm.Order = "5";
            Drain();
            vm.Selected = vm.Realisers.First(r => r.Name.StartsWith("Hairpin bandpass, tapped", StringComparison.Ordinal));
            Drain();
            vm.RunEm();
            while (!vm.Work.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
            Dispatcher.UIThread.RunJobs();
            Console.WriteLine(vm.Status);
            // the metrics the picture shows, the bench's first and then the EM run's, which the capture keeps
            foreach (bool onEm in new[] { false, true })
            {
                vm.ShowEm = onEm;
                Console.WriteLine(vm.MetricsNote);
                foreach (var r in vm.SpecRows.Concat(vm.MatrixRows)) Console.WriteLine($"  {r.Name}: {r.Value} ({r.Target}) {r.Verdict}");
            }
        }
        // CRF_FD_SURVEY=1: every realiser that builds the specification, selected in turn, with its bench's metrics note
        // CRF_FD_SPECS="order,f1,f2,ripple;…": the survey on each specification in turn
        if (Environment.GetEnvironmentVariable("CRF_FD_FAMILY") is { Length: > 0 } fam) { vm.Family = fam; Drain(); }
        var specs = Environment.GetEnvironmentVariable("CRF_FD_SPECS")?.Split(';', StringSplitOptions.RemoveEmptyEntries) ?? [null!];
        if (Environment.GetEnvironmentVariable("CRF_FD_SURVEY") == "1")
          foreach (string? one in specs)
          {
            if (one is not null)
            {
                var p = one.Split(',');
                vm.Order = p[0]; vm.F1 = p[1]; vm.F2 = p[2]; vm.Ripple = p[3];
                vm.Refresh();
                Drain();
                Console.WriteLine($"== order {p[0]}, {p[1]} to {p[2]}, ripple {p[3]}");
            }
            foreach (var row in vm.Realisers.ToList())
            {
                if (!row.Supported) { Console.WriteLine($"{row.Name}: {row.Status}"); continue; }
                vm.Selected = row;
                Drain();
                Console.WriteLine($"{row.Name}: {vm.MetricsNote}" + (vm.MetricsNote.Length == 0 || !row.Supported ? $" [{row.Status} | {vm.Status}]" : ""));
                foreach (var m in vm.SpecRows.Concat(vm.MatrixRows).Where(m => m.Fail)) Console.WriteLine($"    {m.Name}: {m.Value} ({m.Target}) {m.Verdict}");
                // CRF_FD_POLISH=1: Polish where it can, and the metrics after
                if (Environment.GetEnvironmentVariable("CRF_FD_POLISH") == "1" && vm.PolishCommand.CanExecute(null))
                {
                    vm.Polish();
                    while (!vm.Work.IsCompleted) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(20); }
                    Dispatcher.UIThread.RunJobs();
                    Drain();
                    Console.WriteLine($"  polished: {vm.MetricsNote}");
                    foreach (var m in vm.SpecRows.Concat(vm.MatrixRows).Where(m => m.Fail)) Console.WriteLine($"    {m.Name}: {m.Value} ({m.Target}) {m.Verdict}");
                }
            }
          }
        var window = new FilterDesignerWindow { DataContext = vm, Width = width, Height = height };
        window.Show();
        void Settle()
        {
            for (int k = 0; k < 8; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
        }
        Settle();
        // --fd-left / --fd-bottom: the left column and the What Place writes row as a splitter would leave them (the splitters' own minimums hold)
        if ((left ?? bottom) is not null
            && window.GetVisualDescendants().OfType<Avalonia.Controls.Grid>().FirstOrDefault(g => g.Children.OfType<Avalonia.Controls.GridSplitter>().Any()) is { } panes)
        {
            if (left is { } l) panes.ColumnDefinitions[0].Width = new Avalonia.Controls.GridLength(Math.Max(l, panes.ColumnDefinitions[0].MinWidth));
            if (bottom is { } b) panes.RowDefinitions[4].Height = new Avalonia.Controls.GridLength(Math.Max(b, panes.RowDefinitions[4].MinHeight));
            Settle();
        }
        if (busy)
        {
            vm.Working = true;
            var bar = typeof(FilterDesignerWindow).GetField("_realiseBar", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(window)!;
            bar.GetType().GetMethod("Elapsed")!.Invoke(bar, null);
            Settle();
        }
        if (tips && window.GetVisualDescendants().OfType<Avalonia.Controls.ComboBox>()
                          .FirstOrDefault(c => ReferenceEquals(c.ItemsSource, FilterDesignerViewModel.Families)) is { } families)
        {
            families.IsDropDownOpen = true;
            Settle();
            var items = families.GetRealizedContainers().OfType<Avalonia.Controls.ComboBoxItem>().ToList();
            foreach (var item in items) Console.WriteLine($"{item.Content}: {Avalonia.Controls.ToolTip.GetTip(item)}");
            string shown = vm.Family == FilterDesignerViewModel.AnyFamily ? "MCRC" : vm.Family;
            if (items.FirstOrDefault(i => Equals(i.Content, shown)) is { } open) { Avalonia.Controls.ToolTip.SetIsOpen(open, true); Settle(); }
        }
        Console.WriteLine(vm.Status);
        SnapshotSave.Save(window, output);
        Console.WriteLine($"wrote {output}");
        return 0;
    }
}
