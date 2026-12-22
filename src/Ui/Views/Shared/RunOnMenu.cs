using Avalonia.Controls;
using CircuitRF.Design.Remote;
using CircuitRF.Ui.Layout.Em;

namespace CircuitRF.Ui.Views.Shared;

/// <summary>brief-em3d-146 R-em3d146-17 — Simulate ▸ Run On: this computer and the saved hosts, one ticked. It is Settings ▸ Remote's own
/// choice, for the kind of run the active document makes. One set of rows for the in-window menu and macOS's native one.</summary>
public static class RunOnMenu
{
    public const string Header = "Run On", Manage = "Add Host…";

    /// <summary>Each row's words, its host (null: this computer), and whether it is the one chosen.</summary>
    public static IReadOnlyList<(string Text, RemoteHost? Host, bool Chosen)> Rows(RemoteWork work)
    {
        var chosen = EmRunHost.For(work);
        return [("This Computer", null, chosen is null), .. EmRunHost.Hosts.Select(h => (h.Display, (RemoteHost?)h, h.Destination == chosen?.Destination))];
    }

    private static void Choose(RemoteWork work, RemoteHost? host) => RemoteSettings.Update(s => s.Choose(work, host));

    public static void Fill(MenuItem target, RemoteWork work, Action manage)
    {
        target.Items.Clear();
        foreach (var (text, host, chosen) in Rows(work))
        {
            var row = new MenuItem { Header = new TextBlock { Text = text }, ToggleType = MenuItemToggleType.Radio, IsChecked = chosen };
            row.Click += (_, _) => Choose(work, host);
            target.Items.Add(row);
        }
        target.Items.Add(new Separator());
        var add = new MenuItem { Header = Manage };
        add.Click += (_, _) => manage();
        target.Items.Add(add);
    }

    public static void Fill(NativeMenu target, RemoteWork work, Action manage)
    {
        target.Items.Clear();
        foreach (var (text, host, chosen) in Rows(work))
        {
            var row = new NativeMenuItem(text) { ToggleType = MenuItemToggleType.Radio, IsChecked = chosen };
            row.Click += (_, _) => Choose(work, host);
            target.Items.Add(row);
        }
        target.Items.Add(new NativeMenuItemSeparator());
        var add = new NativeMenuItem(Manage);
        add.Click += (_, _) => manage();
        target.Items.Add(add);
    }
}
