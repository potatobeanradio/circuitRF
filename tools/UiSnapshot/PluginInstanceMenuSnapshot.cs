using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Threading;
using CircuitRF.Design.Plugins;
using CircuitRF.Ui.Plugins;

/// <summary>
/// brief S2L-1 gate 2 — the plugin rows a right-click on an SnP instance adds to the schematic's menu, in each of four states, drawn by the
/// code the menu itself uses (<see cref="PluginInstanceRows"/> over <see cref="PluginInstanceMenu"/>): <c>none</c> (no installed plugin and
/// no vetted entry: no rows), <c>vetted</c> (listed, not installed: disabled, with the install tooltip and the Settings row),
/// <c>installed</c> (enabled), <c>deembed</c> (installed, the instance refused: disabled, the reason as its tooltip). The tooltips are
/// printed, since a headless frame cannot show one.
/// </summary>
static class PluginInstanceMenuSnapshot
{
    public static int Show(string state, string output)
    {
        var installed = new List<PluginEntry>();
        var index = new PluginIndex([]);
        string? refusal = null;
        if (state is "installed" or "deembed")
        {
            string dir = Path.Combine(Path.GetTempPath(), "crf-s2l1-snap-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "plugin.json"), """
                { "apiVersion": 3, "id": "example.snp-tool", "name": "SnP Tool", "version": "1.0.0", "summary": "Converts an S-parameter file.",
                  "run": { "python": { "entry": "tool.py" } }, "kind": "action",
                  "contexts": [ {"instance": "SnP", "label": "Convert to Lumped Element…"} ] }
                """);
            installed.Add(PluginCatalog.Read(dir, PluginSource.Linked));
            if (state == "deembed") refusal = "S1 is a de-embedding block: it undoes the network in its file and has none of its own to convert.";
        }
        else if (state == "vetted")
            index = new PluginIndex([new PluginIndexEntry("example.snp2le", "snp2le", null, null, [])
                { Contexts = [new PluginInstanceContext("SnP", "Convert to Lumped Elements…")] }]);
        else if (state != "none") { Console.Error.WriteLine("--plugin-instance-menu takes none, vetted, installed or deembed."); return 2; }

        var rows = PluginInstanceMenu.Items("SnP", installed, index, refusal);
        var panel = new StackPanel { Width = 330, Margin = new Thickness(6) };
        // the menu's own first rows, so the plugin rows are seen after circuitRF's own
        panel.Children.Add(new MenuItem { Header = "Edit Parameters…" });
        panel.Children.Add(new MenuItem { Header = "Disable (Open)" });
        foreach (var control in PluginInstanceRows.Create(rows, _ => { }, _ => { })) panel.Children.Add(control);
        var window = new Window
        {
            Width = 360, Height = 40 + 34 * (2 + rows.Count + (rows.Count > 0 ? 1 : 0)), Content = new Border { Child = panel, Padding = new Thickness(4) },
            SizeToContent = SizeToContent.Manual,
        };
        window.Show();
        for (int k = 0; k < 6; k++) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); window.UpdateLayout(); }
        window.CaptureRenderedFrame()!.Save(output);
        Console.WriteLine($"state {state}: {rows.Count} plugin row(s)");
        foreach (var row in rows) Console.WriteLine($"  [{(row.Enabled ? "enabled" : "disabled")}] {row.Header} — {row.Tooltip}");
        Console.WriteLine($"wrote {output}");
        return 0;
    }
}
