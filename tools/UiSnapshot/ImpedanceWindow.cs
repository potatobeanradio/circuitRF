// --impedance-window <file.clay> -o <out.png> [--finding <kind>] [--trace <id>] [--impedance <freq>] [--diff <ohms>] [--show Dimensions|E|H] [--arrows yes] [--db yes] [--line-calc <out.png>] [--copy <base>]:
// the whole workspace window with the layout open, the Impedance panel docked and run, one finding selected, and Show section pressed;
// copied by Edit ▸ Copy Window's own path. --line-calc presses Open in Line Calculator as well and writes that window.
// --copy presses E and copies at once with Ctrl+C, then writes what a copy holds in each format as <base>.svg, .pdf, .emf and .png.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CircuitRF.Design.Layout.Em;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.ViewModels.Dock;
using CircuitRF.Ui.Views;

internal static class ImpedanceWindow
{
    public static int Run(string clay, string output, Func<string, string?> flag)
    {
        string? cws = CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(clay));
        var vm = new WorkspaceViewModel();
        var main = new WorkspaceWindow { DataContext = vm, Width = 1700, Height = 1050 };
        main.Show();
        Pump(main);
        if (cws is not null) Wait(vm.OpenWorkspacePathAsync(cws), "opening the workspace");
        Wait(vm.OpenOrActivateLayoutAsync(clay), "opening the layout");
        Settle(main, 100);
        var factory = (CircuitRfDockFactory)vm.DockFactory;
        var layout = ((CircuitRF.Ui.Layout.LayoutDocument)factory.DocumentDock!.ActiveDockable!).ActiveViewModel;
        void Buttons(string when)   // . can be pressed, * lit and takes no press, x disabled
        {
            Settle(main, 25);
            var pane = main.GetVisualDescendants().OfType<CircuitRF.Ui.Views.Layout.SideViewPane>().First();
            Console.WriteLine($"{when}: " + string.Join(" ", pane.GetVisualDescendants().OfType<Avalonia.Controls.Primitives.TemplatedControl>()
                .Where(b => b is Button or ComboBox or TextBox && b.TemplatedParent is null).Where(b => b.IsEffectivelyVisible && b.TemplatedParent is null)
                .Select(b => (b.Name ?? (b as Button)?.Command?.GetType().Name[..0] + ToolTip.GetTip(b)) + (!b.IsEffectivelyEnabled ? " x," : !b.IsHitTestVisible ? " *," : " .,"))));
        }
        if (flag("--buttons") == "yes")
        {
            layout.ToggleSideViewCommand.Execute(null);
            Buttons("just opened, reading");
            Wait(layout.SideViewRead, "the side view");
            Buttons("layout cut");
            var strip = main.GetVisualDescendants().OfType<CircuitRF.Ui.Controls.SideViewCanvas>().First();
            strip.Fit();
            Buttons("layout cut, fitted");
            layout.CutAlongCommand.Execute(layout.IsSideCutAlongX ? "y" : "x");
            Buttons("cut the other way");
            layout.ShowTraceCutCommand.Execute(null);
            Buttons("trace, no run");
            Wait(factory.ImpedanceTool!.Panel.RunCommand.ExecuteAsync(null), "the run");
            Buttons("trace, after the run");
            layout.TraceCut.ShowCommand.Execute("Electric");
            var section = main.GetVisualDescendants().OfType<CircuitRF.Ui.Controls.TraceSectionCanvas>().First();
            section.Zoom(2, new Point(200, 60));
            Buttons("E, zoomed");
            section.Fit();
            Buttons("E, fitted");
        }
        if (flag("--trace-first") == "yes")   // the strip opened and Trace pressed before there is a run
        {
            layout.ToggleSideViewCommand.Execute(null);
            layout.ShowTraceCutCommand.Execute(null);
            Settle(main, 100);
            SnapshotSave.WindowCapture = CircuitRF.Ui.Capture.WindowCaptureSettings.Default;
            SnapshotSave.Save(main, Path.ChangeExtension(output, ".before.png"));
            Console.WriteLine($"Trace pressed: panel open {factory.TryFindTool(factory.ImpedanceTool!, out _, out _)}, strip says '{layout.NoTraceText}'");
            Wait(factory.ImpedanceTool!.Panel.RunCommand.ExecuteAsync(null), "the run");
            Settle(main, 20);
            Console.WriteLine($"after the run: {layout.SideShowsTrace}, {layout.TraceCut.Readout}");
        }
        else vm.ShowImpedancePanel(layout);
        Settle(main, 100);
        var panel = factory.ImpedanceTool!.Panel;
        if (flag("--impedance") is { } f) panel.FrequencyText = f;
        if (flag("--diff") is { } zd) panel.DifferentialText = zd;
        Wait(panel.RunCommand.ExecuteAsync(null), "the run");
        if (flag("--settings") != "open") foreach (var e in main.GetVisualDescendants().OfType<Expander>().Where(e => e.DataContext is ImpedanceTool)) e.IsExpanded = false;
        Settle(main, 50);
        string kind = (flag("--finding") ?? "out-of-tolerance").Replace("-", "");
        var rows = panel.Rows.OfType<CircuitRF.Ui.Layout.Impedance.ImpedanceTraceResultRow>().ToList();
        foreach (var r in rows) Console.WriteLine($"{r.Id} {r.VerdictText} {r.Z0Text} {r.TypeText}: {string.Join("; ", r.Trace.Issues.Select(i => i.Kind))}");
        var row = rows.SelectMany(r => r.Children.Select(c => (Trace: r, Finding: c)))
            .FirstOrDefault(p => p.Finding.Issue?.Kind.ToString().Equals(kind, StringComparison.OrdinalIgnoreCase) == true && (flag("--trace") is not { } id || p.Trace.Id == id));
        if (row.Trace is null) { Console.Error.WriteLine($"no {kind} finding"); return 1; }
        row.Trace.IsExpanded = true;
        Settle(main, 10);
        panel.SelectedRow = row.Finding;
        panel.ZoomToSelectedCommand.Execute(null);
        panel.ShowSectionCommand.Execute(null);
        Settle(main, 50);
        var cut = layout.TraceCut;
        if (flag("--show") is { } show) cut.ShowCommand.Execute(show switch { "E" => "Electric", "H" => "Magnetic", _ => "Dimensions" });
        (cut.FieldArrows, cut.FieldInDb) = (flag("--arrows") == "yes", flag("--db") == "yes");
        Settle(main, 50);
        Wait(Task.WhenAll(cut.Reading, cut.Mapping), "the section");
        Settle(main, 20);
        Console.WriteLine($"{cut.Readout} | {cut.Fix}");
        if (flag("--settings") == "open")   // from its first line down
            foreach (var scroll in main.GetVisualDescendants().OfType<ScrollViewer>().Where(v => v.DataContext is ImpedanceTool)) scroll.Offset = default;
        Settle(main, 5);
        SnapshotSave.WindowCapture = CircuitRF.Ui.Capture.WindowCaptureSettings.Default;
        SnapshotSave.Save(main, output);
        Console.WriteLine($"wrote {output}");

        if (flag("--copy") is { } copy)
        {
            var canvas = main.GetVisualDescendants().OfType<CircuitRF.Ui.Controls.TraceSectionCanvas>().First();
            cut.ShowCommand.Execute(flag("--show") == "E" ? "Magnetic" : "Electric");
            canvas.Focus();
            main.KeyPressQwerty(Avalonia.Input.PhysicalKey.C, Avalonia.Input.RawInputModifiers.Meta);
            Console.WriteLine($"at the key: field {(cut.Field is null ? "not yet solved" : "there")}");
            var wanted = canvas.PictureAsync();
            Wait(wanted, "the picture");
            Settle(main, 100);
            Console.WriteLine($"copied with the field: {cut.Field is not null}; {factory.MessagesTool!.Messages.Last().Text}");
            foreach (var format in Enum.GetValues<CircuitRF.Ui.Capture.WindowCaptureFormat>())
                if (CircuitRF.Ui.Capture.PictureCopy.Bytes(wanted.Result!, format, CircuitRF.Ui.Capture.WindowCaptureSettings.Default) is { } bytes)
                {
                    string to = copy + "." + (format == CircuitRF.Ui.Capture.WindowCaptureFormat.Bitmap ? "png" : format.ToString().ToLowerInvariant());
                    File.WriteAllBytes(to, bytes);
                    Console.WriteLine($"wrote {to}, {bytes.Length / 1024} kB");
                }
        }

        if (flag("--line-calc") is { } line)
        {
            CircuitRF.Ui.Views.LineCalc.LineCalcWindow? window = null;
            Window.WindowOpenedEvent.AddClassHandler<CircuitRF.Ui.Views.LineCalc.LineCalcWindow>((w, _) => window = w);
            Wait(cut.OpenInLineCalculatorCommand.ExecuteAsync(null), "the line");
            Settle(main, 20);
            foreach (var m in factory.MessagesTool!.Messages.TakeLast(2)) Console.WriteLine($"  message [{m.Level}] {m.Text}");
            if (window is null) { Console.Error.WriteLine("no Line Calculator opened"); return 1; }
            Wait(((CircuitRF.Ui.LineCalc.LineCalcViewModel)window.DataContext!).Settled, "the calculator");
            Settle(window, 20);
            SnapshotSave.Save(window, Path.GetFullPath(line));
            Console.WriteLine($"wrote {line}");
        }
        return 0;
    }

    private static void Settle(TopLevel window, int rounds)
    {
        for (int i = 0; i < rounds; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Pump(window);
    }

    private static void Pump(TopLevel window)
    {
        for (int i = 0; i < 10; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            window.UpdateLayout();
        }
    }

    private static void Wait(Task work, string what)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (!work.IsCompleted)
        {
            if (clock.Elapsed > TimeSpan.FromSeconds(60)) throw new TimeoutException(what);
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        work.GetAwaiter().GetResult();
    }
}
