// --float-capture <file.c3d> -o <out.svg> [--capture-3d bitmap|lines|filledlines]: a real workspace window with the .c3d open, its tab torn
// off into a floating window (the dock factory's own FloatDockable, so the CrfHostWindow the app builds), and that window copied by
// Edit ▸ Copy Window's own Record + Build. Writes <out>, and <out>.main.svg for the workspace window the tab left.

using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CircuitRF.Ui.Capture;
using CircuitRF.Ui.ViewModels;
using CircuitRF.Ui.ViewModels.Dock;
using CircuitRF.Ui.Views;

internal static class FloatCapture
{
    public static int Run(string c3d, string output, WindowCaptureSettings settings, bool copyAsync = false, bool copyVector = false)
    {
        string? cws = CircuitRF.Design.Workspace.WorkspaceRootFinder.FindAncestorCws(Path.GetDirectoryName(c3d));
        var vm = new WorkspaceViewModel();
        var main = new WorkspaceWindow { DataContext = vm, Width = 1300, Height = 850 };
        main.Show();
        Pump(main);
        if (cws is not null) Wait(vm.OpenWorkspacePathAsync(cws), "opening the workspace");
        vm.OpenOrActivateC3dEditor(c3d);
        for (int i = 0; i < 200; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        Pump(main);

        var factory = (CircuitRfDockFactory)vm.DockFactory;
        var doc = factory.DocumentDock?.ActiveDockable ?? throw new InvalidOperationException("no document is open");
        Console.WriteLine($"floating '{doc.Title}'");
        factory.FloatDockable(doc);
        for (int i = 0; i < 200; i++) { Dispatcher.UIThread.RunJobs(); Thread.Sleep(10); }
        var host = vm.Layout?.Windows?.Select(w => w.Host).OfType<CrfHostWindow>().FirstOrDefault()
                   ?? (factory.FindRoot(doc) as Dock.Model.Controls.IRootDock)?.Window?.Host as CrfHostWindow
                   ?? throw new InvalidOperationException("the tab tore off into no window");
        host.Width = 1000; host.Height = 700;
        Pump(host);
        Console.WriteLine($"floating window {host.Bounds.Width}x{host.Bounds.Height}, {host.GetVisualDescendants().Count()} visuals");
        Save(host, output, settings);
        Save(main, Path.ChangeExtension(output, ".main.svg"), settings);
        if (copyVector)
        {
            // the 3D view's Copy as Vector, reporting as C3dEditorView's menu does (to the view's status line): what the viewport
            // shows after it, and what Messages got
            var view = host.GetVisualDescendants().OfType<CircuitRF.Ui.Views.ThreeD.C3dEditorView>().First();
            var pane = view.GetVisualDescendants().OfType<CircuitRF.Ui.Viewer3D.Viewer3DPane>().First();
            var editor = ((CircuitRF.Ui.ThreeD.C3dEditorDocument)view.DataContext!).ViewModel;
            Wait(CircuitRF.Ui.Views.Viewer3D.Viewer3DVectorExport.CopyAsync(pane, editor.Viewer, t => editor.StatusMessage = t), "Copy as Vector");
            Console.WriteLine($"viewport line after Copy as Vector: '{editor.ViewportLine}' (status '{editor.StatusMessage}')");
            foreach (var m in factory.MessagesTool?.Messages.TakeLast(2) ?? []) Console.WriteLine($"  message [{m.Level}] {m.Text}");
        }
        if (copyAsync)
        {
            // the copy as Edit ▸ Copy Window makes it (its settings are the saved preferences'): off the UI thread, reported to Messages
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Wait(WindowCapture.CopyAsync(host), "Copy Window");
            Console.WriteLine($"CopyAsync took {clock.Elapsed.TotalSeconds:0.00} s");
            foreach (var m in factory.MessagesTool?.Messages.TakeLast(3) ?? []) Console.WriteLine($"  message [{m.Level}] {m.Text}");
        }
        return 0;
    }

    private static void Save(TopLevel window, string path, WindowCaptureSettings settings)
    {
        var notes = new List<string>();
        using var document = WindowCapture.Record(window, settings, notes);
        var payload = WindowCapture.Build(document, settings with { Format = WindowCaptureFormat.Svg }, WindowCaptureFonts.Resolve, notes);
        File.WriteAllText(path, payload.Svg);
        Console.WriteLine($"wrote {path} ({payload.Svg?.Length / 1024} kB){(notes.Count > 0 ? " — " + string.Join(" ", notes) : "")}");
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
    }
}
