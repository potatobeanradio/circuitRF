using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using CircuitRF.Ui.Commands;


/// <summary>
/// <c>--tab-menu &lt;file&gt;</c>: a document tab's context menu (<c>Styles/DocumentTabContextMenu.axaml</c>, the
/// application's own resource) opened on a file-backed document of that path, with no workspace — so the entries that
/// need one (Reveal in Workspace Tree, Save) hide, and the file-only ones (Copy Path, Open &lt;view&gt;) answer as on a
/// real tab.
/// </summary>
static class TabMenuSnapshot
{
    sealed class FileDocument : Dock.Model.Mvvm.Controls.Document, IFileBackedDocument
    {
        public string? FilePath { get; init; }
    }

    public static int Show(string file, string output, double width, double height)
    {
        var doc = new FileDocument { FilePath = Path.GetFullPath(file), Title = Path.GetFileName(file) };
        var menu = (ContextMenu)Application.Current!.FindResource("DocumentTabStripItemContextMenu")!;
        var anchor = new Border { Background = Avalonia.Media.Brushes.Transparent };
        var window = new Window { Width = width, Height = height, Content = anchor };
        window.Show();
        Pump();
        menu.DataContext = doc;
        menu.Open(anchor);
        Pump();
        foreach (var item in menu.Items.OfType<MenuItem>().Where(m => m.IsVisible))
            Console.WriteLine($"item: {item.Header}");
        window.CaptureRenderedFrame()!.Save(output);
        return 0;
    }

    static void Pump()
    {
        for (int i = 0; i < 8; i++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        }
    }
}
